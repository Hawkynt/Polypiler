using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-frontend-sources.feature</c> (#4512 to #4517, #4521, #4523, #4527): sources of the tests of the
/// frontends, vetted, built and run by the pinned go, their values the written-out ones and the interpreter's.
/// </summary>
[Binding, Scope(Feature = "Go backend: sources of the tests of the frontends")]
public sealed class GoFrontendSourceSteps {

  private IrModule? _module;
  private GoTranslation? _translation;

  [Given("^the C# source \"(.*)\"$")]
  public void TheCSharpSource(string source) => this._module = PrototypeFixture.Import("S.cs", source.Replace("\\\"", "\"", StringComparison.Ordinal));

  [Given("^the Kotlin source \"(.*)\"$")]
  public void TheKotlinSource(string source) {
    var imported = KotlinFrontend.Import("snippet.kt", source);
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [Given("^the JavaScript source \"(.*)\" of \"(.*)\"$")]
  public void TheJavaScriptSource(string source, string file) {
    var imported = JavaScriptFrontend.Import(file, source);
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [When("^it is translated to Go$")]
  public void Translate() => this.TranslateFor(GoProfile.Default);

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) => this.TranslateFor(GoProfile.Parse(profile));

  private void TranslateFor(GoProfile profile) {
    this._translation = GoFixtures.Translate(this._module!, profile);
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^Go refuses it with \"(.*)\"$")]
  public void Refuses(string code) => Assert.That(GoFixtures.Translate(this._module!).Problems, Has.Some.Contains(code));

  private string Text => string.Join("\n", this._translation!.Files!.Where(file => file.Path.EndsWith(".go", StringComparison.Ordinal)).Select(file => file.Content));

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void DoesNotContain(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^\"(.*)\" of (-?\\d+) is \"(.*)\" and of (-?\\d+) is \"(.*)\"$")]
  public void Gives(string function, int first, string firstValue, int second, string secondValue) {
    // A number of JavaScript is an f64.
    var isDouble = this._module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.F64;
    PrototypeCall Call(int argument) => new(function, [isDouble ? (object)(double)argument : argument]);
    PrototypeCall[] calls = [Call(first), Call(second)];
    string[] values = [firstValue, secondValue];
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call)), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(values), "go");
  }

}
