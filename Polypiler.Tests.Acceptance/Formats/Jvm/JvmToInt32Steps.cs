using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-to-int32.feature</c> (#3147): the emitted class run by a Java program and listed by javap.</summary>
[Binding, Scope(Feature = "ToInt32 and ToUint32 of ECMA-262 on the JVM")]
public sealed class JvmToInt32Steps {

  private IrModule? _module;
  private string _printed = "";
  private string[] _listing = [];

  [Given("^the JavaScript function \"(.*)\" of two numbers$")]
  public void Source(string function) {
    var imported = JavaScriptFrontend.Import("Words.mjs", $"export {function}\n");
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = JvmEmitter.Legalize(imported.Module! with { Name = "Words" }, () => PrecomputedImplementations.Module);
  }

  [When("^it is translated to JVM bytecode and run by java with ([-0-9.e]+) and ([-0-9.e]+)$")]
  public void Run(string left, string right) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-to-int32-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"),
        $"public class Harness {{ public static void main(String[] args) {{ System.out.println(Integer.toUnsignedString(Words.word({left}d, {right}d))); }} }}\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
      this._listing = Succeeds("javap", ["-p", "-c", "Words.class"], work).Split('\n');
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java prints ([0-9]+)$")]
  public void Prints(string expected) => Assert.That(this._printed, Is.EqualTo(expected));

  [Then("^the class has ([0-9]+) \"([a-z]+)\" and ([0-9]+) call of \"(.+)\"$")]
  public void Has(int count, string instruction, int calls, string method) {
    Assert.That(this._listing.Count(line => line.Contains(instruction, StringComparison.Ordinal)), Is.EqualTo(count));
    Assert.That(this._listing.Count(line => line.Contains("invokestatic", StringComparison.Ordinal) && line.Contains(method, StringComparison.Ordinal)), Is.EqualTo(calls));
  }

}
