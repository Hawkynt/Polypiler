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
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-match-length.feature</c> (#4909): a C# loop that measures a match, called by a Java program.</summary>
[Binding, Scope(Feature = "The length of a match on the JVM")]
public sealed class JvmMatchLengthSteps {

  private const string Helper = "$matching_";

  private IrModule? _module;
  private IReadOnlyList<GeneratedFile> _files = [];

  [Given("^the C# match method \"(.*)\"$")]
  public void Source(string method) {
    var imported = CSharpFrontend.Import("Match.cs", $"using System;\npublic static class Match {{ public {method} }}\n");
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = imported.Module;
  }

  [When(@"^it is translated for (jvm/\d+)$")]
  public void Translated(string name) {
    var profile = JvmProfile.Parse(name);
    var module = JvmEmitter.Legalize(this._module!, () => PrecomputedImplementations.Module, profile);
    this._files = JvmEmitter.Emit(module, profile, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
  }

  [Then("^its class has (a|no) method for matches$")]
  public void HasMethod(string count) => Assert.That(this._files.Any(file => Encoding.Latin1.GetString(file.BinaryContent!).Contains(Helper, StringComparison.Ordinal)), Is.EqualTo(count == "a"));

  [Then(@"^java prints (\d+) for a match of (\d+) bytes and the limit (\d+)$")]
  public void Prints(string result, int length, int limit) => this.Runs(length, 10, limit, result);

  [Then(@"^java throws an (\w+) for a match up to the end and the limit (\d+)$")]
  public void Throws(string exception, int limit) => this.Runs(20, 0, limit, exception);

  /// <summary>Calls the method with two equal runs of bytes, the second of which ends a number of other bytes before the end.</summary>
  private void Runs(int length, int behind, int limit, string result) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-match-length-").FullName;
    try {
      foreach (var file in this._files)
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
        public class Harness {
          public static void main(String[] args) {
            byte[] b = new byte[{{(2 * length) + behind}}];
            for (int i = 0; i < b.length; i++) b[i] = (byte) (i < {{2 * length}} ? i % {{length}} : 99);
            try {
              System.out.println(Match.Length(new Match$Span_B(b, 0, b.length), 0, {{length}}, {{limit}}));
            } catch (RuntimeException e) {
              System.out.println(e.getClass().getSimpleName());
            }
          }
        }
        """);
      Assert.That(JvmTools.Harness(work), Is.EqualTo(result));
    } finally {
      Directory.Delete(work, true);
    }
  }

}
