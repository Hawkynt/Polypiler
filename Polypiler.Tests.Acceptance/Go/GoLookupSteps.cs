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
/// The steps of <c>be-go-slice-lists.feature</c> (#3853), <c>be-go-lookups.feature</c> (#3854),
/// <c>be-go-capacities.feature</c> (#3900), <c>be-go-updates.feature</c> (#3901) and <c>be-go-idle-copies.feature</c>
/// (#3906) in <c>tests/features/lang/go</c>: C# with lists, dictionaries and steps of values, vetted, built and run by the pinned go, and
/// compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: lists that are slice variables"), Scope(Feature = "Go backend: one lookup for a test and a read"),
  Scope(Feature = "Go backend: slices made with their capacity"), Scope(Feature = "Go backend: steps of a value"),
  Scope(Feature = "Go backend: copies nobody needs")]
public sealed class GoLookupSteps {

  private string _source = "";
  private IReadOnlyList<PrototypeCall> _calls = [];
  private IrModule? _module;
  private GoTranslation? _translation;

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# methods of the slice lists$")]
  public void TheLists() => this.Take(GoSliceListCases.Source, GoSliceListCases.Calls);

  [Given("^the C# methods of the lookups$")]
  public void TheLookups() => this.Take(GoLookupCases.Source, GoLookupCases.Calls);

  [Given("^the C# methods that build lists of known lengths$")]
  public void TheCapacities() => this.Take(GoCapacityCases.Source, GoCapacityCases.Calls);

  [Given("^the C# methods that step values$")]
  public void TheSteps() => this.Take(GoUpdateCases.Source, GoUpdateCases.Calls);

  [Given("^the C# methods that hand arrays and lists on$")]
  public void TheCopies() => this.Take(GoIdleCopyCases.Source, GoIdleCopyCases.Calls);

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this.Take(source, []);

  private void Take(string source, IReadOnlyList<PrototypeCall> calls) {
    (this._source, this._calls) = (source, calls);
    this._module = PrototypeFixture.Import("Collections.cs", source);
  }

  [When("^they are translated to Go for \"(.*)\"$")]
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
    var compiled = GeneratedCSharp.CompileSource(this._source);
    var expected = this._calls.Select(call => $"{call}: {PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)}").ToList();
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, this._calls);
    Assert.That(outcomes.Zip(this._calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(expected), this.Text);
  }

  [Then("^an index outside a list ends with \"(.*)\"$")]
  public void EndsWith(string trap) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, GoSliceListCases.Outside), Is.All.EqualTo("trap: " + trap));
  }

}
