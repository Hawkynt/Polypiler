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
/// The steps of <c>tests/features/lang/go/be-go-search.feature</c> (#3053): searches, parts, trims, paddings
/// and code points of strings, vetted, built and run by the pinned go, and compared with what node gives, with
/// the C# compiler's build and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: searches, parts and code points of strings")]
public sealed class GoSearchSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private List<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the JavaScript functions that search and take strings apart$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("search.js", GoSearchCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = [.. GoSearchCases.ScriptCalls];
  }

  [Given("^the C# functions that search and take strings apart$")]
  public void TheMembers() {
    this._module = PrototypeFixture.Import("Search.cs", GoSearchCases.Source);
    var compiled = GeneratedCSharp.CompileSource(GoSearchCases.Source);
    this._cases = [.. GoSearchCases.Calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every call gives what (?:.NET|node) gives$")]
  public void GivesAll() {
    var calls = this._cases.Select(entry => entry.Call).ToList();
    string[] values = [.. this._cases.Select(entry => $"{entry.Call}: {entry.Value}")];
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    Assert.That(this.Outcomes(calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), this.Text);
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^F of \"(.*)\" at (\\d+) and (\\d+) gives \"(.*)\" and \"(.*)\"$")]
  public void Gives(string text, int first, int second, string one, string other)
    => Assert.That(this.Outcomes([new("F", [text, first]), new("F", [text, second])]), Is.EqualTo(new[] { one, other }), this.Text);

  [Then("^F of \"(.*)\" at (\\d+) panics with \"(.*)\"$")]
  public void Panics(string text, int at, string message) => Assert.That(this.Outcomes([new("F", [text, at])]), Is.EqualTo(new[] { "exception: " + message }), this.Text);

  [Then("^F of \"(.*)\" at (\\d+) traps with an index out of range$")]
  public void Traps(string text, int at) {
    var outcome = PrototypeFixture.Trap(IrTrap.IndexOutOfRange);
    Assert.That(PrototypeFixture.InterpretedOutcome(this._module!, new("F", [text, at])), Is.EqualTo(outcome), "the interpreter");
    Assert.That(this.Outcomes([new("F", [text, at])]), Is.EqualTo(new[] { outcome }), this.Text);
  }

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
  }

}
