using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VBScript;

/// <summary>
/// The steps of <c>tests/features/lang/vbs/be-vbs-float-bits.feature</c> (#3550): a function <c>F</c> of a
/// number through the VBScript backend, run by cscript.
/// </summary>
[Binding, Scope(Feature = "The bits of a floating-point number in VBScript")]
public sealed class VBScriptFloatBitsSteps(ScenarioWorkspace workspace) {

  private IrModule? _module;
  private string _output = "";

  private static IrModule Of(IrType result, Func<IrExpr, IrExpr> value) {
    var number = new IrLocal("x", IrType.F64);
    return new("M", [new IrFunction("F", true, result, [number], [], new IrBlock([new IrReturn(value(new IrLocalRef(number)))]))]);
  }

  [Given("^the bits of a number of 64 bits, as two words$")]
  public void TheBits() => this._module = Of(IrType.String, number => {
    var bits = new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [number]);
    IrExpr Word(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [new IrConvert(IrType.U32, value)]);
    return new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
      Word(new IrBinary(IrBinaryOp.ShiftRightLogical, bits, new IrConst(IrType.I32, 32))), new IrStrConst(" "), Word(bits)
    ]);
  });

  [Given("^the number of the bits (\\d+)$")]
  public void TheNumber(long bits) => this._module = Of(IrType.F64, _ => new IrIntrinsic(IrIntrinsicOp.BitsFloat, IrType.F64, [new IrConst(IrType.I64, bits)]));

  [Given("^the binary logarithm of a number$")]
  public void ALogarithm() => this._module = Of(IrType.F64, number => new IrIntrinsic(IrIntrinsicOp.Log2, IrType.F64, [number]));

  [When("^it is translated to VBScript and run by cscript on (.*)$")]
  public void Run(string argument) {
    var module = VBScriptEmitter.Legalize(this._module!, () => PrecomputedImplementations.Module);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    if (!OperatingSystem.IsWindows() && !WineIsThere())
      Assert.Ignore("No cscript runs on this host.");
    var driver = $"\nSub Answer(ByVal x)\n  Dim v\n  On Error Resume Next\n  v = F(x)\n  If Err.Number <> 0 Then v = Err.Source\n  WScript.Echo v\nEnd Sub\nAnswer {argument}\n";
    var run = CScriptHost.Run(workspace.Write("t.vbs", VBScriptEmitter.Emit(module)[0].Content + driver));
    Assert.That((run.TimedOut, run.ExitCode), Is.EqualTo((false, 0)), run.Stderr);
    this._output = run.Stdout.Trim();
  }

  private static bool WineIsThere()
    => Array.Exists((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator), folder => File.Exists(Path.Combine(folder, "wine")));

  [Then("^cscript answers \"(.*)\"$")]
  public void Answers(string expected) => Assert.That(this._output, Is.EqualTo(expected));

}
