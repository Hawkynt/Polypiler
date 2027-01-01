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
/// The steps of <c>tests/features/lang/go/be-go-checked-indexes.feature</c> (#4195): indexes checked to fit 32 bits,
/// vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: indexes Go checks itself")]
public sealed class GoCheckedIndexSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private string? _source;
  private IReadOnlyList<PrototypeCall> _calls = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# methods that check indexes$")]
  public void TheMethods() => (this._source, this._calls, this._module) = (GoCheckedIndexCases.Source, GoCheckedIndexCases.Calls, PrototypeFixture.Import("Checked.cs", GoCheckedIndexCases.Source));

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheSource(string source) {
    var imported = JavaScriptFrontend.Import("module.js", source);
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^every call gives what .NET gives, an overflow as the panic of the index$")]
  public void GivesDotNets() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var compiled = GeneratedCSharp.CompileSource(this._source!);
    var expected = this._calls.Select(call => $"{call}: {OneTrap(PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call))}").ToList();
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, this._calls);
    Assert.That(outcomes.Zip(this._calls, (outcome, call) => $"{call}: {OneTrap(outcome)}"), Is.EqualTo(expected), this.Text);
  }

  /// <summary>An outcome with one name for the traps of an index: a number outside 32 bits is outside the array as well, and .NET's list has a name of its own.</summary>
  private static string OneTrap(string outcome) => outcome is "trap: integer overflow" or "trap: argument out of range" ? "trap: index out of range" : outcome;

}
