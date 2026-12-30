using System;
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
/// The steps of <c>tests/features/lang/go/be-go-big-words.feature</c> (#3924, #3936, #3944, #3945, #3946):
/// <c>BigInt</c> of JavaScript held in 64-bit words where its values are such words, vetted, built and run by the pinned
/// go, its values the written-out ones and the interpreter's.
/// </summary>
[Binding, Scope(Feature = "Go backend: integers of any size that are words")]
public sealed class GoBigWordSteps {

  private IrModule? _module;
  private GoTranslation? _translation;

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheJavaScriptSource(string source) {
    var imported = JavaScriptFrontend.Import("module.js", source);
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

  private string Text => string.Join("\n", this._translation!.Files!.Where(file => file.Path.EndsWith(".go", StringComparison.Ordinal)).Select(file => file.Content));

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void DoesNotContain(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^\"(.*)\" of (-?\\d+) is (-?\\d+) and of (-?\\d+) is (-?\\d+)$")]
  public void Gives(string function, int first, string firstValue, int second, string secondValue) {
    PrototypeCall[] calls = [new(function, [first]), new(function, [second])];
    string[] values = [firstValue, secondValue];
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call)), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(values), "go");
  }

}
