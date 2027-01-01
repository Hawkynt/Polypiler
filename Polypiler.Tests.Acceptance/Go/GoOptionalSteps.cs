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
/// The steps of <c>tests/features/lang/go/be-go-optional-values.feature</c> (#4209, #4228, #4229): structs, numbers and
/// integers of any size that may be missing, vetted, built and run by the pinned go, and compared with the C# compiler's
/// build of the same source or the values node gives.
/// </summary>
[Binding, Scope(Feature = "Go backend: values that may be missing")]
public sealed class GoOptionalSteps {

  private IrModule? _module;
  private GoTranslation? _translation;

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# functions on structs and numbers that may be missing$")]
  public void TheFunctions() => this.TheCSharpSource(GoOptionalCases.Source);

  [Given("^the C# source \"(.*)\"$")]
  public void TheCSharpSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheJavaScriptSource(string source) {
    var imported = JavaScriptFrontend.Import("module.js", source);
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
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
    var compiled = GeneratedCSharp.CompileSource(GoOptionalCases.Source);
    var expected = GoOptionalCases.Calls.Select(call => $"{call}: {PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)}");
    Assert.That(this.Outcomes(GoOptionalCases.Calls).Zip(GoOptionalCases.Calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(expected), this.Text);
  }

  [Then("^(\\w+) of (-?\\d+) is \"(.*)\"$")]
  public void Gives(string function, int argument, string value) {
    var isFloat = this._module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type.IsFloat;
    Assert.That(this.Outcomes([new(function, [isFloat ? (double)argument : (object)argument])]), Is.EqualTo(new[] { value }), this.Text);
  }

  [Then("^(\\w+) of (-?\\d+) panics with \"(.*)\"$")]
  public void Panics(string function, int argument, string text) => this.Gives(function, argument, $"trap: {text}");

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
  }

}
