using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-views.feature</c> (#3279, #3736): the emitted class listed by javap and called by a Java program.</summary>
[Binding, Scope(Feature = "Accesses to a view on the JVM")]
public sealed class JvmViewSteps {

  private IrModule? _module;
  private IReadOnlyList<GeneratedFile> _files = [];

  [Given("^the C# byte method \"(.*)\"$")]
  public void Source(string method) {
    var imported = CSharpFrontend.Import("Views.cs", $"using System;\npublic static class Views {{ public {method} }}\n");
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = imported.Module;
  }

  [When(@"^it is translated for (jvm/\d+)$")]
  public void Translated(string name) {
    var profile = JvmProfile.Parse(name);
    var module = JvmEmitter.Legalize(this._module!, () => PrecomputedImplementations.Module, profile);
    this._files = JvmEmitter.Emit(module, profile, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
  }

  [Then(@"^java returns (\d+) for (\w+) at (\d+) of the bytes 1 to 10$")]
  public void Returns(string value, string method, int index) => this.Calls(method, index, value, "01 02 03 04 05 06 07 08 09 0A");

  [Then(@"^java throws an (\w+) for (\w+) at (\d+) of the bytes 1 to 10 and leaves ""(.*)""$")]
  public void Throws(string exception, string method, int index, string bytes) => this.Calls(method, index, exception, bytes);

  [Then(@"^the method (\w+) has at most (\d+) bytes of code$")]
  public void IsShort(string method, int most) => this.InDirectory(work => {
    var lines = JvmTools.Listing(work, ["-c", "-p", "Views.class"]).Split('\n');
    var last = lines.SkipWhile(line => !line.Contains($" {method}(", StringComparison.Ordinal)).Skip(2).TakeWhile(line => line.Contains(": ", StringComparison.Ordinal)).Last();
    Assert.That(int.Parse(last.Split(':')[0], CultureInfo.InvariantCulture) + 1, Is.LessThanOrEqualTo(most));
  });

  [Then(@"^the method (\w+) makes (a|no) view$")]
  public void MakesAView(string method, string view) => this.InDirectory(work => {
    var lines = JvmTools.Listing(work, ["-c", "-p", "Views.class"]).Split('\n');
    var code = lines.SkipWhile(line => !line.Contains($" {method}(", StringComparison.Ordinal)).Skip(2).TakeWhile(line => line.Contains(": ", StringComparison.Ordinal)).ToList();
    Assert.That(code, Is.Not.Empty);
    Assert.That(code.Any(line => line.Contains("$Span_", StringComparison.Ordinal)), Is.EqualTo(view == "a"));
  });

  private void Calls(string method, int index, string result, string bytes) => this.InDirectory(work => {
    File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
      public class Harness {
        public static void main(String[] args) {
          byte[] b = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
          try {
            System.out.println(Views.{{method}}(b, {{index}}));
          } catch (RuntimeException e) {
            System.out.println(e.getClass().getSimpleName());
          }
          StringBuilder left = new StringBuilder();
          for (byte one : b) left.append(String.format("%02X ", one));
          System.out.println(left.toString().trim());
        }
      }
      """);
    var output = JvmTools.Harness(work);
    Assert.That(output, Is.EqualTo($"{result}\n{bytes}"));
  });

  private void InDirectory(Action<string> action) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-views-").FullName;
    try {
      foreach (var file in this._files)
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      action(work);
    } finally {
      Directory.Delete(work, true);
    }
  }

}
