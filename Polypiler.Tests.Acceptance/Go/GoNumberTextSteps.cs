using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.String;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-numbers.feature</c> (#3734, #4560): numbers read from text and written
/// to it, vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source,
/// with what node gives, with the recorded numbers of .NET and, for the texts of Visual Basic, with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: numbers of text")]
public sealed class GoNumberTextSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private List<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
  }

  [Given("^the C# functions that read and write numbers$")]
  public void TheMembers() {
    this._module = PrototypeFixture.Import("Numbers.cs", GoNumberTextCases.Source);
    var compiled = GeneratedCSharp.CompileSource(GoNumberTextCases.Source);
    this._cases = [.. GoNumberTextCases.Calls.Concat(GoNumberTextCases.RoundingCalls).Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call).Replace("index out of range", "argument out of range", StringComparison.Ordinal)))];
  }

  [Given("^the JavaScript fixture \"(.*)\"$")]
  public void TheFixture(string file) {
    var imported = JavaScriptFrontend.Import(file, File.ReadAllText(NumberTextFixtures.PathOf(file)));
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = [.. GoNumberTextCases.ScriptCalls];
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^the functions that write numbers as Visual Basic does$")]
  public void TheVisualBasicTexts() {
    this._module = GoVisualBasicTextCases.Module;
    this._cases = [.. GoVisualBasicTextCases.Calls.Select(call => (call, PrototypeFixture.InterpretedOutcome(this._module, call)))];
  }

  [Given("^the VBScript source of \"(.*)\"$")]
  public void TheScript(string expression) {
    var imported = VBScriptFrontend.Import("numbers.vbs", $"Function Text()\n  Text = CStr({expression})\nEnd Function\n");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
  }

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every call gives what (?:.NET|node|the interpreter) gives$")]
  public void GivesAll() {
    var calls = this._cases.Select(entry => entry.Call).ToList();
    Assert.That(this.Outcomes(calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(this._cases.Select(entry => $"{entry.Call}: {entry.Value}")), this.Text);
  }

  [Then("^every number of \"(.*)\" gives the text .NET gave$")]
  public void GivesTheRecorded(string path) {
    Assert.That(Path.GetFullPath(Path.Combine(PrototypeFixture.RepositoryRoot, path)), Is.EqualTo(Path.GetFullPath(NumberTextModules.VectorsPath)));
    var (doubles, singles) = (GoNumberTextCases.Recorded(false), GoNumberTextCases.Recorded(true));
    Assert.That((doubles.Texts.Length, singles.Texts.Length), Is.EqualTo((20000, 10000)));
    var texts = this.Outcomes([.. doubles.Numbers.Cast<object>().Select(number => new PrototypeCall("OfDouble", [number])), .. singles.Numbers.Cast<object>().Select(number => new PrototypeCall("OfSingle", [number]))]);
    Assert.That(texts, Is.EqualTo(doubles.Texts.Concat(singles.Texts.Select(text => $"<{text}>"))));
    var unread = this.Outcomes([new("Unread", [doubles.Numbers]), new("UnreadSingles", [singles.Numbers])]);
    Assert.That(unread.Select(outcome => outcome.Split(" | ")[0]), Is.EqualTo(new[] { "0", "0" }), "a text that does not read back");
  }

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^the script gives \"(.*)\"$")]
  public void Gives(string text) {
    PrototypeCall[] calls = [new("Text", [])];
    Assert.That(PrototypeFixture.InterpretedOutcome(this._module!, calls[0]), Is.EqualTo($"String {text}"), "the interpreter");
    Assert.That(this.Outcomes(calls), Is.EqualTo(new[] { text }), this.Text);
  }

}
