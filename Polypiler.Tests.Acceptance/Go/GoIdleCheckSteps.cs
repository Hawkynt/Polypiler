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
/// The steps of <c>tests/features/lang/go/be-go-idle-checks.feature</c> (#3855, #3856, #3857, #3920): checks whose
/// answer is known, vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: checks that cannot fail")]
public sealed class GoIdleCheckSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private List<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# calls on objects that may be missing$")]
  public void TheReceivers() => this.Compile("Receivers", GoIdleCheckCases.Receivers, GoIdleCheckCases.ReceiverCalls);

  [Given("^the C# divisions of numbers at the limits$")]
  public void TheDivisions() => this.Compile("Divisions", GoIdleCheckCases.Divisions, GoIdleCheckCases.DivisionCalls);

  [Given("^the C# checked operations at the limits$")]
  public void TheCheckedOperations() => this.Compile("Checked", GoIdleCheckCases.Checked, GoIdleCheckCases.CheckedCalls);

  [Given("^the C# loads and stores in parts of views$")]
  public void TheParts() {
    this.Compile("Parts", GoIdleCheckCases.Parts, GoIdleCheckCases.PartCalls);
    // Every method here throws an ArgumentOutOfRangeException, which the fixture reports as the trap of an index.
    this._cases = [.. this._cases.Select(entry => (entry.Call, entry.Value.Replace("index out of range", "argument out of range", StringComparison.Ordinal)))];
  }

  private void Compile(string name, string source, IEnumerable<PrototypeCall> calls) {
    this._module = PrototypeFixture.Import(name + ".cs", source);
    var compiled = GeneratedCSharp.CompileSource(source);
    this._cases = [.. calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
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
