using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/spec-target-profile-dimensions.feature</c> (#2199): the dimension
/// table of TARGETS.md, read with the check the unit tests use.
/// </summary>
[Binding, Scope(Feature = "Target profile dimensions")]
public sealed class TargetProfileDimensionSteps {

  private const string Heading = "Target profile is a tuple";

  private string _text = "";
  private List<string> _rows = [];

  /// <summary>The targets guide as it is.</summary>
  [Given("^docs/architecture/TARGETS.md after the change$")]
  public void Targets() => this._text = ReadLf("docs/architecture/TARGETS.md");

  /// <summary>A copy of the targets guide without one row of the dimension table.</summary>
  [Given("^a fixture copy of TARGETS.md without the row " + StepText.Quoted + "$")]
  public void WithoutRow(string row) {
    var text = ReadLf("docs/architecture/TARGETS.md");
    this._text = Regex.Replace(text, @"(?m)^\| " + Regex.Escape(row) + @" \|[^\n]*\n", "", RegexOptions.None, TimeSpan.FromSeconds(1));
    Assert.That(this._text, Is.Not.EqualTo(text));
  }

  /// <summary>Reads the first cells of the dimension table.</summary>
  [When("^the dimension table is read$")]
  public void ReadTable() => this._rows = TableRows(this._text, Heading);

  /// <summary>The table has exactly the rows named, each once.</summary>
  [Then("^it has the rows (.+)$")]
  public void HasRows(string list) {
    var expected = Regex.Matches(list, StepText.Quoted).Select(match => match.Groups[1].Value).ToList();
    Assert.That(expected, Has.Count.EqualTo(9));
    Assert.That(RowErrors(this._rows, expected), Is.Empty);
  }

  /// <summary>The guide and the profile folder's README link only to what exists.</summary>
  [Then("^DocumentationChecks.LinkErrors returns no missing target for the file and for spec/targets/README.md$")]
  public void NoMissingTarget() {
    foreach (var path in new[] { "docs/architecture/TARGETS.md", "spec/targets/README.md" })
      Assert.That(LinkErrors(path, ReadLf(path)), Is.Empty, path);
  }

  /// <summary>The check names the row that is missing, and nothing else.</summary>
  [Then("^the check names the missing row " + StepText.Quoted + "$")]
  public void NamesTheMissingRow(string row) {
    var expected = new[] { "Language/version", "Execution model", "ISA", "CPU extensions", "OS/environment", "ABI", "Resource limits", "Semantic contract", "Objective" };
    Assert.That(RowErrors(this._rows, expected), Is.EqualTo(new[] { "missing row " + row }));
  }

}
