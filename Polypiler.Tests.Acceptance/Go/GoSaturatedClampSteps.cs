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
/// The steps of <c>tests/features/lang/go/be-go-saturated-clamps.feature</c> (#3670): numbers clamped to the range of
/// an integer type, vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: numbers clamped to the range of an integer")]
public sealed class GoSaturatedClampSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private List<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# clamps in front of and behind conversions$")]
  public void TheClamps() {
    this._module = PrototypeFixture.Import("Pixels.cs", GoSaturatedClampCases.Source);
    var compiled = GeneratedCSharp.CompileSource(GoSaturatedClampCases.Source);
    this._cases = [.. GoSaturatedClampCases.Calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^every call gives what .NET gives$")]
  public void GivesDotNets() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var calls = this._cases.Select(entry => entry.Call).ToList();
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(this._cases.Select(entry => $"{entry.Call}: {entry.Value}")), this.Text);
  }

}
