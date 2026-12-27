using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-loop-variables.feature</c> (#3729): closures that capture the counters
/// of JavaScript loops, vetted, built and run by the pinned go, and compared with the values node gave.
/// </summary>
[Binding, Scope(Feature = "Go backend: loop variables closures capture")]
public sealed class GoLoopVariableSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the JavaScript loops whose counters closures capture$")]
  public void TheLoops() => this.TheSource(GoLoopVariableCases.Source);

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheSource(string source) => this._module = JavaScriptFrontend.Import("m.mjs", source).Module!;

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go \"(.*)\"$")]
  public void Check(string profile) => this._problems = GoFixtures.Translate(this._module!, GoProfile.Parse(profile)).Problems;

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^every call gives what node gives$")]
  public void GivesNodes() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var calls = GoLoopVariableCases.Calls;
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
    var expected = GoLoopVariableCases.Expected.Zip(calls, (value, call) => $"{call}: {value.ToString(CultureInfo.InvariantCulture)}");
    Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(expected), this.Text);
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

}
