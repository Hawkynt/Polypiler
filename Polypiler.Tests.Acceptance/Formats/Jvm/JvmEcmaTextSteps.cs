using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-ecma-text.feature</c> (#2894): the emitted class called by a Java program.</summary>
[Binding, Scope(Feature = "Number text, parseInt and regular-expression tests of JavaScript on the JVM")]
public sealed class JvmEcmaTextSteps {

  private IrModule? _module;
  private Func<string, string> _argument = text => $"\"{text}\"";
  private string _output = "";
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  private static IrModule Module(IrType parameter, Func<IrExpr, IrExpr> body) {
    var value = new IrLocal("value", parameter);
    var result = body(new IrLocalRef(value));
    return new("EcmaText", [new IrFunction("Of", true, result.Type, [value], [], new IrBlock([new IrReturn(result)]))]);
  }

  [Given("^a module that formats a double as ECMA-262 does$")]
  public void Formats() {
    this._module = Module(IrType.F64, value => new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [value]));
    this._argument = number => $"Double.parseDouble(\"{number}\")";
  }

  [Given(@"^a module that parses an integer of radix (\d+) as ECMA-262 does$")]
  public void Parses(int radix)
    => this._module = Module(IrType.String, value => new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [value, new IrConst(IrType.I32, radix)]));

  [Given("^a module that tests its text against \"(.*)\"$")]
  public void Tests(string pattern) => this._module = Module(IrType.String, value => RegexOperations.Test(value, pattern, ""));

  [When("^it is checked for the JVM$")]
  public void Checked() => this._diagnostics = JvmEmitter.Check(this._module!);

  [When("^it is translated to JVM bytecode and run by java on \"(.*)\"$")]
  public void Run(string value) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-ecma-text-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"),
        $"public class Harness {{ public static void main(String[] args) {{ System.out.println(EcmaText.Of({this._argument(value)})); }} }}\n");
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

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string what) {
    Assert.That(this._diagnostics, Has.Count.EqualTo(1));
    Assert.That((this._diagnostics[0].Code, this._diagnostics[0].Message), Is.EqualTo((code, $"{what} is not supported by the JVM backend")));
  }

}
