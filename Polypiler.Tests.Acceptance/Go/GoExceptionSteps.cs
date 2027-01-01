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
/// The steps of <c>tests/features/lang/go/be-go-exceptions.feature</c> (#3032): every way out of a <c>try</c> in C#
/// and the forms of the Cipher files in JavaScript, vetted, built and run by the pinned go, and compared with the
/// C# compiler's build, with what node gives and with the interpreter; and of <c>be-go-exception-classes.feature</c>
/// (#2960), the same for exception classes the module declares, for clauses of classes of the library (#3212) and for
/// filters that test the class of the exception (#3231); and for the panics of indexes checked to be an int (#3461);
/// and of <c>be-go-inner-exceptions.feature</c> (#4657).
/// </summary>
[Binding, Scope(Feature = "Go backend: handlers of exceptions"), Scope(Feature = "Go backend: exception classes of the module"), Scope(Feature = "Go backend: inner exceptions")]
public sealed class GoExceptionSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];
  private List<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# handlers of every way out of a try$")]
  public void TheHandlers() => this.Compile(GoExceptionCases.Source, GoExceptionCases.Calls);

  [Given("^the C# exception classes thrown, caught, tested and cast$")]
  public void TheClasses() => this.Compile(GoExceptionClassCases.Source, GoExceptionClassCases.Calls);

  [Given("^the C# handlers of classes of the library$")]
  public void TheLibrary() => this.Compile(GoLibraryExceptionCases.Source, GoLibraryExceptionCases.Calls);

  [Given("^the C# handlers of an index outside a list$")]
  public void TheLists() => this.Compile(GoLibraryExceptionCases.Lists, GoLibraryExceptionCases.ListCalls);

  [Given("^the C# handlers of an index outside a list beside one outside an array$")]
  public void TheListsAndArrays() => this.Compile(GoLibraryExceptionCases.Both, GoLibraryExceptionCases.BothCalls);

  [Given("^the C# filters that test the class of the exception$")]
  public void TheFilters() => this.Compile(GoExceptionFilterCases.Source, GoExceptionFilterCases.Calls);

  [Given("^the C# indexes checked to be an int$")]
  public void TheIndexes() => this.Compile(GoIndexCases.Source, GoIndexCases.Calls);

  [Given("^the C# exceptions with inner exceptions$")]
  public void TheInner() => this.Compile(GoInnerExceptionCases.Source, GoInnerExceptionCases.Calls);

  [Given("^the C# exceptions with inner exceptions told by class$")]
  public void TheInnerByClass() => this.Compile(GoInnerExceptionCases.Classes, GoInnerExceptionCases.ClassCalls);

  [Given("^a module with files that makes an (IoError|Exception) with an inner exception$")]
  public void TheHosted(string name) {
    var type = IrExceptionClass.All.First(known => known.Name == name);
    this._module = GoInnerExceptionModules.Hosted(type, IrExceptionClass.Constructor(type, 2));
  }

  private void Compile(string source, IReadOnlyList<PrototypeCall> calls) {
    this._module = PrototypeFixture.Import("Handlers.cs", source);
    var compiled = GeneratedCSharp.CompileSource(source);
    this._cases = [.. calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the JavaScript handlers$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("handlers.js", GoExceptionCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = [.. GoExceptionCases.ScriptCalls];
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void ContainsNo(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^every call gives what (?:.NET|node) gives$")]
  public void Gives() {
    var calls = this._cases.Select(entry => entry.Call).ToList();
    string[] values = [.. this._cases.Select(entry => $"{entry.Call}: {entry.Value}")];
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), this.Text);
  }

  [Then("^\"(.*)\" of (.*) panics with \"(.*)\"$")]
  public void Panics(string function, int argument, string message) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [new(function, [argument])]), Is.EqualTo(new[] { "exception: " + message }));
  }

  [Then("^\"([^\"]*)\" of the path \"([^\"]*)\" gives (.*)$")]
  public void GivesOfAPath(string function, string path, string value) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [new(function, [path])]), Is.EqualTo(new[] { value }).IgnoreCase);
  }

  [Then("^\"([^\"]*)\" gives (.*)$")]
  public void GivesOne(string function, string value) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [new(function, [])]), Is.EqualTo(new[] { value }).IgnoreCase);
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

}
