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
/// The steps of <c>tests/features/lang/go/be-go-pointers.feature</c> (#3696): code written with pointers, vetted, built
/// and run by the pinned go, and compared with the C# compiler's build of it.
/// </summary>
[Binding, Scope(Feature = "Go backend: bounded pointers")]
public sealed class GoPointerSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];
  private List<(PrototypeCall Call, string Value)> _cases = [];
  private List<(PrototypeCall Call, string Value)> _traps = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# fixture of pointers$")]
  public void TheFixture() {
    this._module = PointerFixtures.Imported("Pointers");
    this._cases = [.. PointerFixtures.Calls().Select(call => (call, PointerFixtures.DotNet("Pointers", call)))];
    // The null pointer is the slice without elements in Go, which has no element to read.
    this._traps = [.. PointerFixtures.Traps().Select(entry => (entry.Call, entry.Trap == IrTrap.InvalidOperation ? "trap: invalid operation" : "trap: index out of range"))];
  }

  [Given("^the C# kernels written with pointers$")]
  public void TheKernels() {
    this._module = PrototypeFixture.Import("Kernels.cs", GoPointerCases.Source);
    var compiled = GeneratedCSharp.CompileSource(GoPointerCases.Source);
    this._cases = [.. GoPointerCases.Calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
    this._traps = [.. GoPointerCases.Traps];
  }

  [Given("^the C# fixture of FNV-1a written with pointers$")]
  public void TheHash() {
    this._module = PointerFixtures.Imported("Fnv1aPointer");
    this._cases = [.. new[] { "", "a", "foobar" }.Select(text => new PrototypeCall("Hash", [System.Text.Encoding.ASCII.GetBytes(text)])).Select(call => (call, PointerFixtures.DotNet("Fnv1aPointer", call)))];
  }

  [Given("^a C# function that catches an index outside of a pinned element$")]
  public void TheClause() {
    this._module = PrototypeFixture.Import("S.cs", GoPointerCases.Clauses);
    this._cases = [.. GoPointerCases.Caught];
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void DoesNotContain(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^every call gives (?:what .NET gives|the value or the caught -1)$")]
  public void Gives() => this.Compare(this._cases);

  [Then("^every call that leaves its region panics$")]
  public void Panics() => this.Compare(this._traps);

  [Then("^reading element (\\d+) of (\\d+) through a pointer traps with \"(.*)\"$")]
  public void Traps(int index, int count, string text) => this.Compare([(new("At", [Enumerable.Range(4, count).ToArray(), index]), "trap: " + text)]);

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string text) => Assert.That(this._problems, Has.Some.Contains(text));

  private void Compare(List<(PrototypeCall Call, string Value)> cases) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var calls = cases.Select(entry => entry.Call).ToList();
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"),
      Is.EqualTo(cases.Select(entry => $"{entry.Call}: {entry.Value}")), this.Text);
  }

}
