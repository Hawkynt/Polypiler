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
/// The steps of <c>tests/features/lang/go/be-go-endian.feature</c> (#3081) and
/// <c>be-go-array-operations.feature</c> (#3082): words in arrays of bytes, copies and fills, vetted, built and
/// run by the pinned go, and compared with what .NET and node give and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: words in arrays of bytes"), Scope(Feature = "Go backend: copies and fills of arrays")]
public sealed class GoArrayOperationSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private List<(PrototypeCall Call, string Value)> _cases = [];

  [Given("^the C# functions that read and write words$")]
  public void TheWords() => this.Compiled("Words.cs", GoEndianCases.Source, GoEndianCases.Calls);

  [Given("^the C# functions that copy and fill arrays$")]
  public void TheArrays() => this.Compiled("Arrays.cs", GoArrayOperationCases.Source, GoArrayOperationCases.Calls);

  [Given("^the JavaScript functions that read and write words$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("words.js", GoEndianCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = [.. GoEndianCases.ScriptCalls];
  }

  [Given("^the functions of a word at any index$")]
  public void TheWordsAtAnyIndex() => (this._module, this._cases) = (GoEndianCases.Bounds, [.. GoEndianCases.BoundsCalls]);

  [Given("^the functions that copy any range$")]
  public void TheRanges() => (this._module, this._cases) = (GoArrayOperationCases.Bounds, [.. GoArrayOperationCases.BoundsCalls]);

  private void Compiled(string name, string source, IReadOnlyList<PrototypeCall> calls) {
    this._module = PrototypeFixture.Import(name, source);
    var compiled = GeneratedCSharp.CompileSource(source);
    this._cases = [.. calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [When("^they are translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every call gives (?:what .NET gives|what node gives|its outcome)$")]
  public void GivesAll() {
    var calls = this._cases.Select(entry => entry.Call).ToList();
    string[] values = [.. this._cases.Select(entry => $"{entry.Call}: {entry.Value}")];
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
    Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), string.Join("\n", this._translation.Files!.Select(file => file.Content)));
  }

}
