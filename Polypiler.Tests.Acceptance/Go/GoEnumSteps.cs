using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-enums.feature</c> (#3728, #3735): the operations on enums,
/// vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: operations on enums")]
public sealed class GoEnumSteps {

  private IrModule? _module;
  private GoTranslation? _translation;

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# enums$")]
  public void TheEnums() => this._module = PrototypeFixture.Import("Enums.cs", GoEnumCases.Source);

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^every call gives what .NET gives$")]
  public void GivesDotNets() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var calls = GoEnumCases.Calls;
    var compiled = GeneratedCSharp.CompileSource(GoEnumCases.Source);
    var expected = calls.Select(call => $"{call}: {PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)}").ToList();
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
    Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(expected), this.Text);
  }

  [Then("^the call of \"(.*)\" with \"(.*)\" ends with \"(.*)\"$")]
  public void EndsWith(string method, string argument, string trap) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [new(method, [argument])]), Is.EqualTo(new[] { "trap: " + trap }));
  }

}
