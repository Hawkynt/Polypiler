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
/// The steps of <c>tests/features/lang/go/be-go-classes.feature</c> (#2898), <c>be-go-casts.feature</c> (#2914, #4043) and
/// <c>be-go-object-literals.feature</c> (#3590): C# classes translated as
/// <c>translate</c> does it, vetted, built and run by the pinned go, and compared with the C# compiler's
/// build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: classes"), Scope(Feature = "Go backend: type tests and casts"), Scope(Feature = "Go backend: objects as struct literals")]
public sealed class GoClassSteps {

  private IrModule? _module;
  private string _source = GoClassCases.Source;
  private IReadOnlyList<PrototypeCall> _calls = GoClassCases.Calls;
  private IrTrap _failure = IrTrap.NullReference;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# classes of the hierarchy$")]
  public void TheClasses() => this._module = PrototypeFixture.Import("Hierarchy.cs", GoClassCases.Source);

  [Given("^the C# classes with type tests and casts$")]
  public void TheCasts() {
    (this._source, this._calls, this._failure) = (GoClassCases.Casts, GoClassCases.CastCalls, IrTrap.InvalidCast);
    this._module = PrototypeFixture.Import("Casts.cs", this._source);
  }

  [Given("^the C# classes whose objects are cast more than once$")]
  public void TheRepeatedCasts() {
    (this._source, this._calls, this._failure) = (GoClassCases.RepeatedCasts, GoClassCases.RepeatedCastCalls, IrTrap.InvalidCast);
    this._module = PrototypeFixture.Import("Casts.cs", this._source);
  }

  [Given("^the C# classes of the struct literals$")]
  public void TheLiterals() {
    (this._source, this._calls) = (GoObjectLiteralCases.Source, GoObjectLiteralCases.Calls);
    this._module = PrototypeFixture.Import("Objects.cs", this._source);
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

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
    var compiled = GeneratedCSharp.CompileSource(this._source);
    var expected = this._calls.Select(call => PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)).ToList();
    Assert.That(expected, Has.Some.EqualTo(PrototypeFixture.Trap(this._failure)), $"the cases reach {this._failure}");
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, this._calls), Is.EqualTo(expected), this.Text);
  }

  [Then("^what ran before a call on null failed is what the IR states$")]
  public void RunsInTheOrderOfTheIr() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [.. GoClassCases.Order.Select(entry => entry.Call)]), Is.EqualTo(GoClassCases.Order.Select(entry => entry.Outcome)), this.Text);
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

}
