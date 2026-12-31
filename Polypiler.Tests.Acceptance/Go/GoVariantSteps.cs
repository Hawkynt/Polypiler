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
/// The steps of <c>tests/features/lang/go/be-go-variants.feature</c> (#4392): values of the dynamic type, vetted, built and
/// run by the pinned go, and compared with the interpreter or the values node gives.
/// </summary>
[Binding, Scope(Feature = "Go backend: values whose kind is known when the program runs")]
public sealed class GoVariantSteps {

  private IrModule? _module;
  private int _cases;
  private GoTranslation? _translation;

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the module of values (of every kind|in every place|that hold .*|whose text may be missing)$")]
  public void TheModule(string values) {
    (var make, this._cases) = GoVariantCases.Modules[values];
    this._module = make();
    Assert.That(IrVerifier.Verify(this._module), Is.Empty);
  }

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheJavaScriptSource(string source) {
    var imported = JavaScriptFrontend.Import("module.js", source);
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^every call gives what the interpreter gives$")]
  public void GivesTheInterpreters() {
    var calls = GoVariantCases.Calls(this._module!, this._cases);
    Assert.That(calls, Is.Not.Empty);
    Assert.That(this.Outcomes(calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"),
      Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}")), this.Text);
  }

  [Then("^(\\w+) of (-?\\d+) is \"(.*)\"$")]
  public void Gives(string function, int argument, string value) {
    var isFloat = this._module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type.IsFloat;
    Assert.That(this.Outcomes([new(function, [isFloat ? (double)argument : (object)argument])]), Is.EqualTo(new[] { value }), this.Text);
  }

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return [.. GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Select(GoVariantCases.Outcome)];
  }

}
