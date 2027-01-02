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
/// The steps of <c>tests/features/lang/go/be-go-null.feature</c> (#2965, #3123, #4922): arrays that may be null in C#
/// and strings that may be in JavaScript, vetted, built and run by the pinned go, and compared with the C#
/// compiler's build, with what node gives and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: strings and arrays that may be null")]
public sealed class GoNullSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];
  private List<(PrototypeCall Call, string Value)> _cases = [];

  /// <summary>Whether the interpreter runs the module: it has no array of strings with <c>null</c> in it yet (#3125).</summary>
  private bool _isInterpreted = true;

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# classes with arrays that may be null$")]
  public void TheArrays() {
    this._module = PrototypeFixture.Import("Nulls.cs", GoNullCases.Source);
    var compiled = GeneratedCSharp.CompileSource(GoNullCases.Source);
    this._cases = [.. GoNullCases.Calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the C# functions that join strings that may be null$")]
  public void TheJoined() {
    this._module = PrototypeFixture.Import("Joined.cs", GoNullFunctionCases.Joined);
    var compiled = GeneratedCSharp.CompileSource(GoNullFunctionCases.Joined);
    this._cases = [.. GoNullFunctionCases.JoinedCalls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the JavaScript classes with strings that may be null$")]
  public void TheStrings() {
    var imported = JavaScriptFrontend.Import("nulls.js", GoNullCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = [.. GoNullCases.ScriptCalls];
  }

  [Given("^the JavaScript table of strings with free places$")]
  public void TheTable() {
    var imported = JavaScriptFrontend.Import("elements.js", GoNullCases.Elements);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = [.. GoNullCases.ElementCalls];
    this._isInterpreted = false;
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheScript(string source) => this._module = JavaScriptFrontend.Import("m.js", source).Module;

  [Given("^a function that puts a string it has tested for null into a list$")]
  public void AStringInAList() {
    var text = new IrLocal("s", IrType.String);
    var list = new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.String), [new IrLocalRef(text)]);
    this._module = new("M", [new("f", true, list.Type, [text], [], new IrBlock([
      new IrIf(new IrIsNull(new IrLocalRef(text)), new IrBlock([new IrReturn(list)]), null), new IrReturn(new IrNull(list.Type))
    ]))]);
  }

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void ContainsNot(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^every call gives what (?:.NET|node) gives$")]
  public void Gives() {
    var calls = this._cases.Select(entry => entry.Call).ToList();
    string[] values = [.. this._cases.Select(entry => $"{entry.Call}: {entry.Value}")];
    Assert.That(values, Has.Some.Contains(PrototypeFixture.Trap(IrTrap.NullReference)), "the cases reach the trap");
    if (this._isInterpreted)
      Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), this.Text);
  }

  [Then("^f of \"(.*)\" fails with \"(.*)\"$")]
  public void Fails(string text, string message) => this.Runs(text, "exception: " + message);

  [Then("^f of \"(.*)\" gives (\\d+)$")]
  [Then("^f of \"(.*)\" gives \"(.*)\"$")]
  public void Gives(string text, string value) => this.Runs(text, value);

  private void Runs(string text, string outcome) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [new("f", [text])]), Is.EqualTo(new[] { outcome }), this.Text);
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

}
