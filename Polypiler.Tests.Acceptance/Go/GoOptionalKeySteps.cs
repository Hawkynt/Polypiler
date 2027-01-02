using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-optional-keys.feature</c> (#4894): Kotlin with nullable keys, vetted,
/// built and run by the pinned go and compared with what the JVM gave for the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: maps with nullable keys")]
public sealed class GoOptionalKeySteps {

  private IrModule _module = null!;
  private GoTranslation _translation = null!;

  private string Text => string.Join("\n", this._translation.Files!.Select(file => file.Content));

  [Given("^the Kotlin functions with nullable keys$")]
  public void TheFunctions() => this.TheSource(GoOptionalKeyCases.Source);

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

  [Then("^every call gives what kotlinc gives$")]
  public void GivesTheJvms()
    => Assert.That(this.Outcomes(GoOptionalKeyCases.Calls).Zip(GoOptionalKeyCases.Calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(GoOptionalKeyCases.Outcomes.Select(outcome => $"{outcome.Call}: {outcome.Expected}")));

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation.Files!, this._translation.Names!, calls);
  }

}
