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
/// The steps of <c>tests/features/lang/go/be-go-known-lengths.feature</c> (#3923, #3927, #4154, #4432): tests of the length of an array or a list,
/// vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source.
/// </summary>
[Binding, Scope(Feature = "Go backend: lengths of arrays that are known")]
public sealed class GoKnownLengthSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private string? _source;
  private IReadOnlyList<PrototypeCall> _calls = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# methods that ask for lengths$")]
  public void TheMethods() => this.Take(GoKnownLengthCases.Source, GoKnownLengthCases.Calls);

  [Given("^the C# methods that ask for lengths in fields$")]
  public void TheFields() => this.Take(GoKnownLengthCases.Fields, GoKnownLengthCases.FieldCalls);

  [Given("^the C# source \"(.*)\"$")]
  public void TheSharpSource(string source) => this.Take(source, []);

  private void Take(string source, IReadOnlyList<PrototypeCall> calls) => (this._source, this._calls, this._module) = (source, calls, PrototypeFixture.Import("Lengths.cs", source));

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

  [Then("^\"(.*)\" of (-?\\d+) is (-?\\d+) and of (-?\\d+) is (-?\\d+)$")]
  public void Gives(string function, int first, string firstValue, int second, string secondValue) {
    PrototypeCall[] calls = [new(function, [first]), new(function, [second])];
    string[] values = [firstValue, secondValue];
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call)), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(values), "go");
  }

  [Then("^every call gives what .NET gives$")]
  public void GivesDotNets() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var compiled = GeneratedCSharp.CompileSource(this._source!);
    var expected = this._calls.Select(call => $"{call}: {PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)}").ToList();
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, this._calls);
    Assert.That(outcomes.Zip(this._calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(expected), this.Text);
  }

}
