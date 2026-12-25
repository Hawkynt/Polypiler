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
/// The steps of <c>tests/features/lang/go/be-go-array-identity.feature</c> (#3001): arrays compared by identity,
/// vetted, built and run by the pinned go, and compared with what node gives and with the
/// interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: identity of two arrays")]
public sealed class GoArrayIdentitySteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private List<(PrototypeCall Call, string Value)> _cases = [];

  [Given("^the JavaScript functions that compare arrays$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("identity.js", GoArrayIdentityCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = [.. GoArrayIdentityCases.ScriptCalls];
  }

  [Given("^the functions that compare arrays that may be null$")]
  public void TheAbsent() {
    this._module = GoArrayIdentityCases.Absent;
    this._cases = [.. GoArrayIdentityCases.AbsentCalls];
  }

  [When("^they are translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every call gives (?:what node gives|its value)$")]
  public void GivesAll() {
    var calls = this._cases.Select(entry => entry.Call).ToList();
    string[] values = [.. this._cases.Select(entry => $"{entry.Call}: {entry.Value}{Unchanged(entry.Call)}")];
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
    Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), string.Join("\n", this._translation.Files!.Select(file => file.Content)));
  }

  /// <summary>The arrays a call is given, which an outcome shows after it: no function changes them.</summary>
  private static string Unchanged(PrototypeCall call) => string.Concat(call.Arguments.OfType<byte[]>().Select(array => $" | [{string.Join(",", array)}]"));

  [Then("^the call with two empty arrays panics with \"(.*)\"$")]
  public void Panics(string text) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [GoArrayIdentityCases.Undecided]), Is.EqualTo(new[] { "exception: " + text }));
  }

}
