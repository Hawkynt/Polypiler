using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VBScript;

/// <summary>
/// The steps of <c>tests/features/lang/vbs/be-vbs-in-place.feature</c> (#3465) and
/// <c>be-vbs-array-arguments.feature</c> (#3468, #3469): a function <c>F</c> through the VBScript backend,
/// called under cscript, or its refusal.
/// </summary>
[Binding, Scope(Feature = "Statements inside expressions in VBScript"), Scope(Feature = "Arrays passed to a function in VBScript")]
public sealed class VBScriptCallSteps(ScenarioWorkspace workspace) {

  private IrModule? _module;
  private string[] _refusals = [];
  private string _script = "";
  private string _output = "";

  [Given("^a JavaScript function of k with the body \"(.*)\"$")]
  public void AJavaScriptFunction(string body) {
    var imported = JavaScriptFrontend.Import("t.mjs", $"/** @param {{int32}} k @returns {{int32}} */\nexport function F(k) {{ {body} }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    this._module = imported.Module;
  }

  [Given("^a C# class with the members \"(.*)\" and a function F with the body \"(.*)\"$")]
  public void ACSharpClass(string members, string body) {
    var imported = CSharpFrontend.Import("T.cs", $"using System; public static class T {{ {members} public static int F() {{ {body} }} }}");
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = imported.Module;
  }

  [Given("^an async function that awaits in statements after an operand$")]
  public void AnAsyncFunction() {
    var x = new IrLocal("x", IrType.I32);
    var read = new IrLocalRef(x);
    var got = new IrAwait(new IrAsync(IrAsyncOp.FromResult, IrType.Async(IrType.I32), [read]));
    var sum = new IrBinary(IrBinaryOp.Add, read, new IrBlockValue(new IrBlock([new IrAssign(x, got)]), read));
    this._module = new IrModule("Later", [new IrFunction("F", true, IrType.Async(IrType.I32), [x], [], new IrBlock([new IrReturn(sum)]))]);
  }

  [When("^it is translated to VBScript$")]
  public void Translated() {
    var module = VBScriptEmitter.Legalize(this._module!, () => Polypiler.Cli.PrecomputedImplementations.Module);
    this._refusals = [.. IrBlockValues.Refusals(module, "vbscript").Select(refusal => refusal.Code), .. VBScriptEmitter.Check(module).Select(problem => problem.Code)];
    if (this._refusals.Length == 0)
      this._script = VBScriptEmitter.Emit(module)[0].Content;
  }

  [When("^it is translated to VBScript and called under cscript$")]
  public void Called() => this.Run("");

  [When("^it is translated to VBScript and called with (\\d+) under cscript$")]
  public void Called(string argument) => this.Run(argument);

  private void Run(string argument) {
    this.Translated();
    Assert.That(this._refusals, Is.Empty);
    if (!OperatingSystem.IsWindows() && !Array.Exists((Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator), folder => System.IO.File.Exists(System.IO.Path.Combine(folder, "wine"))))
      Assert.Ignore("No cscript runs on this host.");
    var run = CScriptHost.Run(workspace.Write("t.vbs", this._script + $"\nWScript.Echo F({argument})\n"));
    Assert.That((run.TimedOut, run.ExitCode, run.Stderr), Is.EqualTo((false, 0, "")));
    this._output = run.Stdout.Trim();
  }

  [Then("^cscript answers \"([^\"]*)\"$")]
  public void Answers(string expected) => Assert.That(this._output, Is.EqualTo(expected));

  [Then("^cscript answers \"([^\"]*)\" and the script holds no closure$")]
  public void AnswersWithoutAClosure(string expected) {
    this.Answers(expected);
    Assert.That(this._script, Does.Not.Contain("ply_Clos").And.Not.Contain("New ply_Cell"));
  }

  [Then("^the translation is refused with (PLY\\d{4})$")]
  public void Refused(string code) => Assert.That(this._refusals, Does.Contain(code));

}
