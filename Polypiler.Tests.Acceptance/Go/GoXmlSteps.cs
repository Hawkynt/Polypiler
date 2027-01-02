using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Kotlin.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-xml.feature</c> (#4861): XML documents parsed by the package, vetted,
/// built and run by the pinned go, and compared with the trees the JDK has made of them, with what <c>kotlinc</c>
/// has recorded for the fixture of Kotlin's and, for the bytes, with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: XML documents")]
public sealed partial class GoXmlSteps {

  private IrModule _module = null!;
  private GoTranslation _translation = null!;

  /// <summary>A line of a recording: a function, its arguments and the value.</summary>
  [GeneratedRegex(@"^(\w+)\(([-\d, ]*)\) => (.*)$")]
  private static partial Regex Recorded();

  [Given("^the functions that write the tree of a document$")]
  public void TheFunctions() => this._module = GoXmlCases.Module;

  [Given("^the Kotlin fixture \"(.*)\"$")]
  public void TheFixture(string name) => this._module = KotlinFixture.Import(name);

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every recorded document has the tree of the JDK or fails as there$")]
  public void HasTheTreeOfTheJdk() {
    var rows = GoXmlCases.Recorded;
    Assert.That(this.Outcomes([.. rows.Select(row => row.Call)]).Zip(rows, (outcome, row) => $"{row.Call}: {outcome}"), Is.EqualTo(rows.Select(row => $"{row.Call}: {row.Tree}")));
  }

  [Then("^every charset, declaration and mark gives what the interpreter gives$")]
  public void GivesTheInterpreters() {
    var calls = GoXmlCases.Encoded;
    Assert.That(this.Outcomes(calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module, call)}")));
  }

  [Then("^\"(.*)\" of \"(.*)\" in charset (\\d) is \"(.*)\"$")]
  public void Gives(string function, string text, int charset, string tree)
    => Assert.That(this.Outcomes([new(function, [text, charset, 0])]), Is.EqualTo(new[] { tree }));

  [Then("^every call gives what kotlinc has recorded$")]
  public void GivesTheRecorded() {
    var recorded = File.ReadAllLines(KotlinFixture.RecordingOf(this._module.Name)).Select(line => Recorded().Match(line)).ToList();
    Assert.That(recorded, Has.Count.GreaterThan(50).And.All.Property("Success").True);
    var calls = recorded.Select(line => new PrototypeCall(line.Groups[1].Value, [.. line.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(argument => (object)int.Parse(argument))])).ToList();
    Assert.That(this.Outcomes(calls).Zip(recorded, (outcome, line) => $"{line.Groups[1]}({line.Groups[2]}) => {outcome}"), Is.EqualTo(recorded.Select(line => line.Value)));
  }

  [Then("^the index (-?\\d+) and the index (\\d+) of \"(.*)\" are out of range, and 0 and 1 are not$")]
  public void AreOutOfRange(int below, int above, string text) {
    string[] functions = ["ChildAt", "AttributeAt", "ValueAt"];
    var outside = PrototypeFixture.Trap(IrTrap.IndexOutOfRange);
    Assert.That(this.Outcomes([.. functions.SelectMany(function => new[] { below, 0, 1, above }, (function, index) => new PrototypeCall(function, [text, index]))]),
      Is.EqualTo(new[] { outside, "#text", "n", outside, outside, "a", "b", outside, outside, "1", "2", outside }));
  }

  [Then("^the charset (\\d) and the charset (\\d) are arguments out of range$")]
  public void AreArgumentsOutOfRange(int below, int above)
    => Assert.That(this.Outcomes([new("TreeOfBytes", ["<m/>", below, 0]), new("TreeOfBytes", ["<m/>", above, 0])]), Is.All.EqualTo(PrototypeFixture.Trap(IrTrap.ArgumentOutOfRange)));

  [Then("^only the document has no parent$")]
  public void OnlyTheDocumentHasNoParent()
    => Assert.That(this.Outcomes([new("IsOrphan", ["<m/>"]), new("IsRoot", ["<m/>"]), new("ParentAt", ["<m><n/></m>", 0])]), Is.EqualTo(new[] { "true", "false", "m" }));

  [Then("^(\\d+) levels of entities give a text of (\\d+) characters$")]
  public void GiveAText(int levels, int length)
    => Assert.That(this.Outcomes([new("LengthOfText", [GoXmlCases.Multiplied(levels), IrXml.ExternalEntitiesEmpty])]), Is.EqualTo(new[] { length.ToString() }));

  [Then("^(\\d+) levels of entities fail the parse$")]
  public void FailTheParse(int levels)
    => Assert.That(this.Outcomes([new("Tree", [GoXmlCases.Multiplied(levels), IrXml.ExternalEntitiesEmpty])]), Is.EqualTo(new[] { "failed" }));

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation.Files!, this._translation.Names!, calls);
  }

}
