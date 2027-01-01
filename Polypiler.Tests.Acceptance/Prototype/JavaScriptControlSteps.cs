using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Prototype;

/// <summary>
/// The steps of <c>tests/features/lang/js/fe-js-control.feature</c> (#229): a function written from its
/// signature and body, imported and interpreted, and held to what node does with the original.
/// </summary>
[Binding, Scope(Feature = "JavaScript frontend: branches, loops, switch and jumps")]
public sealed partial class JavaScriptControlSteps(PrototypeScenario scenario) {

  private PrototypeCall? _call;
  private string _interpreted = "";

  [Given(@"^the JavaScript function (\w+)\(([^)]*)\): (\w+) with the body$")]
  public void Function(string name, string parameters, string result, string body) {
    var declared = Parameter().Matches(parameters).Select(match => (Name: match.Groups["name"].Value, Type: match.Groups["type"].Value)).ToList();
    var doc = string.Concat(declared.Select(parameter => $" * @param {{{parameter.Type}}} {parameter.Name}\n"));
    scenario.Script("control.mjs", $"/**\n{doc} * @returns {{{result}}}\n */\nexport function {name}({string.Join(", ", declared.Select(parameter => parameter.Name))}) {{\n{body}\n}}\n");
  }

  [When(@"^the function is imported and interpreted with (-?\d+)$")]
  public void Interpreted(int argument) {
    var text = File.ReadAllText(scenario.Workspace.Resolve(scenario.Source));
    var module = JavaScriptFixture.Import(scenario.Source, text);
    this._call = new PrototypeCall(module.Functions.Single().Name, [argument]);
    this._interpreted = PrototypeFixture.InterpretedOutcome(module, this._call);
  }

  [Then(@"^the imported function returns (-?\d+)$")]
  public void Returns(int expected) => Assert.That(this._interpreted, Is.EqualTo(expected.ToString(CultureInfo.InvariantCulture)));

  [Then("^node returns the same for that call$")]
  public void Node() => Assert.That(Toolchain.NodeOutcomes(scenario.Workspace.Path, scenario.Source, [this._call!], true).Single(), Is.EqualTo(this._interpreted));

  [GeneratedRegex(@"(?<name>\w+): (?<type>\w+)")]
  private static partial Regex Parameter();

}
