using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Kotlin.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-hash-maps.feature</c> (#4578): Kotlin that walks a <c>HashMap</c>, vetted,
/// built and run by the pinned go and compared with what the JVM gave for the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: maps in the order of the JVM")]
public sealed class GoHashMapSteps {

  private IrModule _module = null!;
  private GoTranslation _translation = null!;

  private string Text => string.Join("\n", this._translation.Files!.Select(file => file.Content));

  [Given("^the Kotlin functions that walk a HashMap or a HashSet$")]
  public void TheFunctions() => this.TheSource(GoHashMapCases.Source);

  [Given("^the Kotlin fixture \"(.*)\"$")]
  public void TheFixture(string name) => this._module = KotlinFixture.Import(name);

  [Given("^the Kotlin source \"(.*)\"$")]
  public void TheSource(string source) {
    var imported = KotlinFrontend.Import("snippet.kt", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module!;
  }

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every call gives what the JVM gives$")]
  public void GivesTheJvms()
    => Assert.That(this.Outcomes(GoHashMapCases.Calls).Zip(GoHashMapCases.Calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(GoHashMapCases.Outcomes.Select(outcome => $"{outcome.Call}: {outcome.Expected}")));

  [Then("^every call gives what kotlinc has recorded$")]
  public void GivesTheRecorded() {
    var calls = KotlinFixture.Cases(this._module);
    var outcomes = this.Outcomes(calls);
    Assert.That(calls.Select((call, index) => KotlinFixture.Line(call, outcomes[index])), Is.EqualTo(KotlinFixture.RecordedLines(this._module.Name)));
  }

  [Then("^\"(.*)\" of (-?\\d+) is \"(.*)\" and of (-?\\d+) is \"(.*)\"$")]
  public void Gives(string function, int first, string firstValue, int second, string secondValue) {
    PrototypeCall[] calls = [new(function, [first]), new(function, [second])];
    string[] values = [firstValue, secondValue];
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module, call)), Is.EqualTo(values), "the interpreter");
    Assert.That(this.Outcomes(calls), Is.EqualTo(values), "go");
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation.Files!, this._translation.Names!, calls);
  }

}
