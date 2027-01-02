using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-method-values.feature</c> (#3714, #4921): methods of C# classes as function
/// values, and functions of strings that may be null as such, vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: methods as function values")]
public sealed class GoMethodValueSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private string _source = "";
  private IReadOnlyList<PrototypeCall> _calls = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# classes whose methods are used as function values$")]
  public void TheMethods() => this.Compare("Methods.cs", GoMethodValueCases.Source, GoMethodValueCases.Calls);

  [Given("^the C# functions that take and give strings that may be null as values$")]
  public void TheNullStrings() => this.Compare("Functions.cs", GoNullFunctionCases.Source, GoNullFunctionCases.Calls);

  private void Compare(string file, string source, IReadOnlyList<PrototypeCall> calls) {
    this._module = PrototypeFixture.Import(file, source);
    (this._source, this._calls) = (source, calls);
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^a class whose method tests its string for null and is used as a function value$")]
  public void OfANullString() => this._module = GoMethodValueCases.OfANullString();

  [Given("^a JavaScript class that asks whether it was given a function$")]
  public void TheAsked() {
    var imported = JavaScriptFrontend.Import("asked.mjs", GoMethodValueCases.Asked);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
  }

  [Then("^every call gives what node gives$")]
  public void GivesNodes() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [.. GoMethodValueCases.AskedCalls.Select(entry => entry.Call)]);
    Assert.That(outcomes, Is.EqualTo(GoMethodValueCases.AskedCalls.Select(entry => entry.Value)), this.Text);
  }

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
    var calls = this._calls;
    var compiled = GeneratedCSharp.CompileSource(this._source);
    var expected = calls.Select(call => $"{call}: {PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)}").ToList();
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
    Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(expected), this.Text);
  }
}
