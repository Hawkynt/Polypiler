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
/// The steps of <c>tests/features/lang/go/be-go-strings.feature</c> (#2994): strings made of the code
/// units of others and tests of regular expressions, vetted, built and run by the pinned go, and compared
/// with what node gives and with the interpreter, those cut by bytes behind a test for ASCII among them (#3478); half of a surrogate pair, which Go has no string for, panics.
/// </summary>
[Binding, Scope(Feature = "Go backend: strings made of code units and regular-expression tests")]
public sealed class GoStringSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];
  private IReadOnlyList<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the JavaScript functions that make strings and test patterns$")]
  public void TheScript() => this.Import(GoStringCases.Script, GoStringCases.Calls);

  [Given("^the JavaScript functions that cut texts they have tested$")]
  public void TheTestedTexts() => this.Import(GoAsciiTextCases.Script, GoAsciiTextCases.Calls);

  [Given("^the JavaScript functions that test patterns of halves of surrogate pairs$")]
  public void TheHalves() => this.Import(GoPairPatternCases.Script, GoPairPatternCases.Calls);

  private void Import(string script, IReadOnlyList<(PrototypeCall Call, string Value)> cases) {
    var imported = JavaScriptFrontend.Import("strings.js", script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = cases;
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^a function that tests its parameter with the pattern \"(.*)\"$")]
  public void ThePattern(string pattern) {
    var text = new IrLocal("s", IrType.String);
    this._module = new("M", [new("f", true, IrType.Bool, [text], [], new IrBlock([new IrReturn(RegexOperations.Test(new IrLocalRef(text), pattern, ""))]))]);
  }

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^every call gives what node gives$")]
  public void GivesNodes() {
    string[] values = [.. this._cases.Select(entry => $"{entry.Call}: {entry.Value}")];
    var calls = this._cases.Select(entry => entry.Call).ToList();
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    Assert.That(this.Outcomes(calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), this.Text);
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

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

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
  }

}
