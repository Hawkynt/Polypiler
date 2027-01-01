using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-cursors.feature</c> (#4454, #4455): Python functions that step iterators,
/// vetted, built and run by the pinned go, and compared with what CPython gave for them.
/// </summary>
[Binding, Scope(Feature = "Go backend: iterators that next steps")]
public sealed class GoCursorSteps {

  private IrModule _module = null!;
  private GoTranslation _translation = null!;

  [Given("^the Python functions that step iterators and raise built-in exceptions$")]
  public void TheFunctions() => this.TheSource(GoCursorCases.Source);

  [Given("^the Python source \"(.*)\"$")]
  public void TheSource(string source) {
    var imported = PythonFrontend.Import("source.py", source.Replace("\\n", "\n").ReplaceLineEndings("\n"), new PythonImportOptions { Modules = _ => null });
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    this._module = imported.Module!;
  }

  [When("^they are translated to Go for \"(.*)\"$")]
  public void Translate(string profile) => this._translation = GoFixtures.Translate(this._module, GoProfile.Parse(profile));

  [Then("^the translation is refused with \"(.*)\"$")]
  public void IsRefused(string code) => Assert.That(this._translation.Problems, Is.Not.Empty.And.All.Contain(code));

  [Then("^the package does not contain \"(.*)\"$")]
  public void ContainsNo(string text) {
    Assert.That(this._translation.Problems, Is.Empty);
    Assert.That(string.Join("\n", this._translation.Files!.Select(file => file.Content)), Does.Not.Contain(text));
  }

  [Then("^every call gives what CPython gives$")]
  public void GivesPythons() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(this._translation.Problems, Is.Empty);
    var calls = GoCursorCases.Calls.Select(entry => entry.Call).ToList();
    Assert.That(GoDriver.Outcomes(this._translation.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(GoCursorCases.Calls.Select(entry => $"{entry.Call}: {entry.Value}")));
  }

}
