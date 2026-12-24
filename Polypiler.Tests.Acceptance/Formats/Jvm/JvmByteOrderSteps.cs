using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-byte-order.feature</c> (#3062): the emitted class listed by javap and called by a Java program.</summary>
[Binding, Scope(Feature = "Words of a byte array on the JVM")]
public sealed class JvmByteOrderSteps {

  private IrModule? _module;
  private IReadOnlyList<GeneratedFile> _files = [];

  [Given("^the C# byte method \"(.*)\"$")]
  public void Source(string method) {
    var imported = CSharpFrontend.Import("Words.cs", $"using System;\nusing System.Buffers.Binary;\npublic static class Words {{ public {method} }}\n");
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = imported.Module;
  }

  [When(@"^it is translated for (jvm/\d+)$")]
  public void Translated(string name) {
    var profile = JvmProfile.Parse(name);
    var module = JvmEmitter.Legalize(this._module!, () => PrecomputedImplementations.Module, profile);
    this._files = JvmEmitter.Emit(module, profile, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
  }

  [Then("^its code loads and stores no single byte$")]
  public void NoSingleByte() => this.InDirectory(work => {
    var listing = Succeeds("javap", ["-c", "-p", .. this._files.Select(file => file.Path)], work);
    Assert.That(listing, Does.Contain("java/lang/invoke/VarHandle.get").And.Contain("java/lang/invoke/VarHandle.set"));
    Assert.That(listing, Does.Not.Contain("baload").And.Not.Contain("bastore"));
  });

  [Then("^no class of it names java/lang/invoke/VarHandle$")]
  public void NoHandle() {
    Assert.That(this._files, Is.Not.Empty);
    Assert.That(this._files.Select(file => Encoding.Latin1.GetString(file.BinaryContent!)), Has.None.Contains("java/lang/invoke/VarHandle"));
  }

  [Then(@"^java returns 0x([0-9A-F]+) for (\w+) at (\d+) of the bytes 1 to 10 and leaves ""(.*)""$")]
  public void Returns(string value, string method, int index, string bytes) => this.Calls(method, index, value, bytes);

  [Then(@"^java throws an IndexOutOfBoundsException for (\w+) at (\d+) of the bytes 1 to 10 and leaves ""(.*)""$")]
  public void Throws(string method, int index, string bytes) => this.Calls(method, index, "IndexOutOfBoundsException", bytes);

  private void Calls(string method, int index, string result, string bytes) => this.InDirectory(work => {
    File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
      public class Harness {
        public static void main(String[] args) {
          byte[] b = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
          try {
            System.out.println(String.format("%016X", Words.{{method}}(b, {{index}})));
          } catch (IndexOutOfBoundsException e) {
            System.out.println("IndexOutOfBoundsException");
          }
          StringBuilder left = new StringBuilder();
          for (byte one : b) left.append(String.format("%02X ", one));
          System.out.println(left.toString().trim());
        }
      }
      """);
    Succeeds("javac", ["-cp", ".", "Harness.java"], work);
    var output = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Replace("\r\n", "\n").Trim();
    Assert.That(output, Is.EqualTo($"{result}\n{bytes}"));
  });

  private void InDirectory(Action<string> action) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-byte-order-").FullName;
    try {
      foreach (var file in this._files)
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      action(work);
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

}
