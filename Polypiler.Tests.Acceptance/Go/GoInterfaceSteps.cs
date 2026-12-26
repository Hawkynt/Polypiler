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
/// The steps of <c>tests/features/lang/go/be-go-interfaces.feature</c> (#3628): C# classes behind interfaces,
/// vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: interfaces")]
public sealed class GoInterfaceSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# interfaces and the classes that implement them$")]
  public void TheInterfaces() => this._module = PrototypeFixture.Import("Interfaces.cs", GoInterfaceCases.Source);

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^a class and its base class that each implement the method of an interface$")]
  public void Twice() => this._module = GoInterfaceCases.Twice();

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
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^every call gives what .NET gives$")]
  public void GivesDotNets() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var calls = GoInterfaceCases.Calls;
    var compiled = GeneratedCSharp.CompileSource(GoInterfaceCases.Source);
    var expected = calls.Select(call => $"{call}: {PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)}").ToList();
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
    Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(expected), this.Text);
  }

  [Then("^a call on null runs none of its arguments, as the IR states$")]
  public void ChecksFirst()
    => Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [GoInterfaceCases.OnNull]), Is.EqualTo(new[] { "9" }));

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

}
