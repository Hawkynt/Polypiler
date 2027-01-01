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
/// The steps of <c>tests/features/lang/go/be-go-value-operations.feature</c> (#3663, #3664): clamps of
/// floating-point numbers and the equality and the order of generic definitions, vetted, built and run by the
/// pinned go, and compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: clamps, equality and order of values")]
public sealed class GoValueSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _refusals = [];
  private List<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  private void Take(string file, string source, IEnumerable<PrototypeCall> calls) {
    this._module = PrototypeFixture.Import(file, source);
    var compiled = GeneratedCSharp.CompileSource(source);
    this._cases = [.. calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the C# clamps of floating-point numbers$")]
  public void TheClamps() => this.Take("Clamps.cs", GoValueCases.Clamps, GoValueCases.ClampCalls);

  [Given("^the C# equalities and orders of each type$")]
  public void TheOrders() => this.Take("Orders.cs", GoValueCases.Orders, GoValueCases.OrderCalls);

  [Given("^the C# fixture of generic searches$")]
  public void TheFixture() {
    this._module = GenericsFixtures.Imported("Search");
    this._cases = [.. GenericsFixtures.Calls().Where(entry => entry.File == "Search").Select(entry => (entry.Call, PrototypeFixture.InvokedOutcome(GenericsFixtures.Compiled(entry.Class, entry.Call.Method), entry.Call)))];
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^its translation to Go for \"(.*)\" is checked$")]
  public void Check(string profile) => this._refusals = GoFixtures.Translate(this._module!, GoProfile.Parse(profile)).Problems;

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^it is refused with \"(.*)\"$")]
  public void IsRefused(string code) => Assert.That(this._refusals, Has.Count.EqualTo(1).And.One.Contains(code));

  [Then("^every call gives what .NET gives$")]
  public void GivesDotNets() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var calls = this._cases.Select(entry => entry.Call).ToList();
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(this._cases.Select(entry => $"{entry.Call}: {entry.Value}")), this.Text);
  }

}
