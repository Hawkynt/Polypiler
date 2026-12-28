using System;
using System.Globalization;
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
/// The steps of <c>tests/features/lang/go/be-go-replaced-array-globals.feature</c> (#4016): array variables of a module that a
/// statement replaces, vetted, built and run by the pinned go. The calls of a scenario share the state of one process, as they
/// do in node, whose values the tables hold.
/// </summary>
[Binding, Scope(Feature = "Go backend: an array of the package that a statement replaces")]
public sealed class GoReplacedGlobalSteps {

  private IrModule? _module;
  private GoTranslation? _translation;

  [Given("^the JavaScript module$")]
  public void TheModule(string source) {
    var imported = JavaScriptFrontend.Import("module.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
  }

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  private string Text => string.Join("\n", this._translation!.Files!.Where(file => file.Path.EndsWith(".go", StringComparison.Ordinal)).Select(file => file.Content));

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the calls give in this order$")]
  public void Give(DataTable table) {
    var calls = table.Rows.Select(row => this.Call(row["call"].Split(' '))).ToList();
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
    Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(table.Rows.Zip(calls, (row, call) => $"{call}: {row["value"]}")), this.Text);
  }

  /// <summary>A call by its words, the name and the arguments, each argument of the type its parameter has.</summary>
  private PrototypeCall Call(string[] words) {
    var parameters = this._module!.Functions.Single(function => function.Name == words[0]).Parameters;
    return new(words[0], [.. words.Skip(1).Zip(parameters, (word, parameter) => parameter.Type.IsInteger ? (object)int.Parse(word, CultureInfo.InvariantCulture) : double.Parse(word, CultureInfo.InvariantCulture))]);
  }

}
