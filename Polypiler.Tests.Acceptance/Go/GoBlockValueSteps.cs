using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-block-values.feature</c> (#3044): compound assignments in C#
/// and assignments that are values in JavaScript, vetted, built and run by the pinned go, and compared with the
/// C# compiler's build, with what node gives and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: statements inside an expression")]
public sealed class GoBlockValueSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private List<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# compound assignments$")]
  public void TheAssignments() {
    this._module = PrototypeFixture.Import("Assignments.cs", GoBlockValueCases.Source);
    var compiled = GeneratedCSharp.CompileSource(GoBlockValueCases.Source);
    this._cases = [.. GoBlockValueCases.Calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the JavaScript functions that assign inside an expression$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("assignments.js", GoBlockValueCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = [.. GoBlockValueCases.ScriptCalls];
  }

  [Given("^a module that calls a lambda of one parameter where it is made$")]
  public void ACalledLambda() {
    var (x, p) = (new IrLocal("x", IrType.I32), new IrLocal("p", IrType.I32));
    var lambda = IrLambda.Of([p], IrType.I32, [], new IrBlock([
      new IrWhile(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(p), new IrConst(IrType.I32, 9)), new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(p), new IrConst(IrType.I32, 40)), new IrBlock([new IrReturn(new IrLocalRef(p))]), null),
        new IrAssign(p, new IrBinary(IrBinaryOp.ShiftRight, new IrLocalRef(p), new IrConst(IrType.I32, 1)))
      ])),
      new IrReturn(new IrConst(IrType.I32, 1))
    ]));
    this._module = new("M", [new IrFunction("f", true, IrType.I32, [x], [], new IrBlock([new IrReturn(new IrInvoke(IrType.I32, lambda, [new IrLocalRef(x)]))]))]);
  }

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^every call gives what (?:.NET|node) gives$")]
  public void Gives() {
    var calls = this._cases.Select(entry => entry.Call).ToList();
    string[] values = [.. this._cases.Select(entry => $"{entry.Call}: {entry.Value}")];
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), this.Text);
  }

}
