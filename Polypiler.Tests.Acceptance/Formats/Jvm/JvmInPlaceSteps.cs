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

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-in-place.feature</c> (#2953): the emitted class called by a Java program.</summary>
[Binding, Scope(Feature = "Statements inside an expression on the JVM")]
public sealed class JvmInPlaceSteps {

  private IrModule? _module;
  private string _output = "";
  private string[] _classes = [];

  [Given("^the JavaScript function \"(.*)\" of a number x$")]
  public void Source(string body) {
    var imported = JavaScriptFrontend.Import("InPlace.mjs", $"export function run(x) {{ {body} }}\n");
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = JvmEmitter.Legalize(imported.Module! with { Name = "InPlace" }, () => PrecomputedImplementations.Module);
  }

  [Given("^a module that calls a lambda of one parameter where it is made$")]
  public void Parameter() {
    var x = new IrLocal("x", IrType.F64);
    var by = new IrLocal("by", IrType.F64);
    var lambda = IrLambda.Of([by], IrType.F64, [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(x), new IrLocalRef(by)))]));
    var one = new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(1));
    this._module = new("InPlace", [new IrFunction("run", true, IrType.F64, [x], [], new IrBlock([new IrReturn(new IrInvoke(IrType.F64, lambda, [one]))]))]);
  }

  [When(@"^it is translated to JVM bytecode and run by java on (\d+)$")]
  public void Run(int value) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-in-place-").FullName;
    try {
      var files = JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
      this._classes = [.. files.Select(file => file.Path)];
      foreach (var file in files)
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"),
        $"public class Harness {{ public static void main(String[] args) {{ System.out.println((long) InPlace.run({value})); }} }}\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._output = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java printed \"(.*)\"$")]
  public void Printed(string text) => Assert.That(this._output, Is.EqualTo(text));

  [Then("^the classes hold no closure$")]
  public void NoClosure() => Assert.That(this._classes, Has.None.Contains("$Lam").And.None.Contains("$Cell"));

  [Then("^the classes hold a closure$")]
  public void AClosure() => Assert.That(this._classes, Has.Some.Contains("$Lam"));

}
