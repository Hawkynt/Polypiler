using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VBScript;

/// <summary>
/// The steps of <c>tests/features/lang/vbs/be-vbs-trims-and-nan.feature</c> (#3388, #3389): a function
/// <c>F</c> of a text through the VBScript backend, run by cscript.
/// </summary>
[Binding, Scope(Feature = "White space and NaN in VBScript")]
public sealed class VBScriptTrimAndNaNSteps(ScenarioWorkspace workspace) {

  private static readonly IrConst _nan = new(IrType.F64, IrOperators.Bits(IrType.F64, double.NaN));

  private IrModule? _module;
  private string _output = "";
  private IReadOnlyList<Diagnostic> _problems = [];

  private static IrModule Of(IrType result, Func<IrExpr, IrStmt[]> body) {
    var text = new IrLocal("s", IrType.String);
    return new("M", [new IrFunction("F", true, result, [text], [], new IrBlock(body(new IrLocalRef(text))))]);
  }

  private static IrIntrinsic LengthOf(IrExpr text) => new(IrIntrinsicOp.StrLength, IrType.I32, [text]);

  [Given("^the trim of the (Ecma|DotNet) white space$")]
  public void ATrim(WhitespaceSet set)
    => this._module = Of(IrType.I32, text => [new IrReturn(LengthOf(new IrIntrinsic(IrIntrinsicOp.StrTrim, IrType.String, [text, StringOperations.Set(set)])))]);

  [Given("^a function that returns NaN for an empty text and 1 for another$")]
  public void ANaN() => this._module = Of(IrType.F64, text => [
    new IrIf(new IrBinary(IrBinaryOp.Equal, LengthOf(text), new IrConst(IrType.I32, 0)), new IrBlock([new IrReturn(_nan)]), null),
    new IrReturn(new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1)))
  ]);

  [Given("^a constant table that holds a NaN$")]
  public void ATable() => this._module = new("M", [], [new("table", IrType.Array(IrType.F64), [_nan.Value])]);

  [When("^it is translated to VBScript and run by cscript on (.*)$")]
  public void Run(string argument) {
    Assert.That(VBScriptEmitter.Check(this._module!), Is.Empty);
    if (!OperatingSystem.IsWindows() && !WineIsThere())
      Assert.Ignore("No cscript runs on this host.");
    var driver = $"\nSub Answer(ByVal s)\n  Dim v\n  On Error Resume Next\n  v = F(s)\n  If Err.Number <> 0 Then v = Err.Source\n  WScript.Echo v\nEnd Sub\nAnswer {argument}\n";
    var run = CScriptHost.Run(workspace.Write("t.vbs", VBScriptEmitter.Emit(this._module!)[0].Content + driver));
    Assert.That((run.TimedOut, run.ExitCode), Is.EqualTo((false, 0)), run.Stderr);
    this._output = run.Stdout.Trim();
  }

  private static bool WineIsThere()
    => Array.Exists((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator), folder => File.Exists(Path.Combine(folder, "wine")));

  [When("^it is checked for VBScript$")]
  public void Check() => this._problems = VBScriptEmitter.Check(this._module!);

  [Then("^cscript answers \"(.*)\"$")]
  public void Answers(string expected) => Assert.That(this._output, Is.EqualTo(expected));

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems.Select(problem => problem.Code), Is.EqualTo(new[] { code }));

}
