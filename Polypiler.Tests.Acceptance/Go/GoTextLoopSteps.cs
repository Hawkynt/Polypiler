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
/// The steps of <c>tests/features/lang/go/be-go-text-loops.feature</c> (#4245, #4246, #4247): loops over the code units
/// of a string and loops that append to one, vetted, built and run by the pinned go, and compared with what node or .NET
/// gives and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: loops over strings")]
public sealed class GoTextLoopSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private string? _source;

  private string Text => this._translation!.Files!.Single(file => file.Path.EndsWith(".go", StringComparison.Ordinal) && !file.Path.EndsWith("polyrt.go", StringComparison.Ordinal)).Content;

  [Given("^the JavaScript functions that walk and build strings$")]
  public void TheScript() => this.TheSource(GoTextLoopCases.Script);

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheSource(string source) {
    var imported = JavaScriptFrontend.Import("loops.js", source);
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheClass(string source) => (this._source, this._module) = (source, PrototypeFixture.Import("S.cs", source));

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every call gives what node gives$")]
  public void GivesNodes() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    string[] values = [.. GoTextLoopCases.Calls.Select(entry => $"{entry.Call}: {entry.Value}")];
    var calls = GoTextLoopCases.Calls.Select(entry => entry.Call).ToList();
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
    Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), this.Text);
  }

  [Then("^F and G give what .NET gives for texts of one, two, three and four bytes a character$")]
  public void GivesDotNets() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var compiled = GeneratedCSharp.CompileSource(this._source!);
    PrototypeCall[] calls = [.. new[] { "", "a", "abc", "\u00E9b", "\u20AC", "a\uD83D\uDE00b" }.SelectMany(text => new PrototypeCall[] { new("F", [text]), new("G", [text]) })];
    var expected = calls.Select(call => PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(expected), this.Text);
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

}
