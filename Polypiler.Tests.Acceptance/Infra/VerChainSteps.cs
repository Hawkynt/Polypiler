using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/ver-chain.feature</c> (#2239): the table of the section
/// "Verification chain" of <c>docs/quality/VERIFICATION.md</c>, read by <see cref="VerificationChainRows"/>
/// and checked by <see cref="VerificationChainErrors"/>.
/// </summary>
[Binding, Scope(Feature = "The verification chain")]
public sealed class VerChainSteps {

  private const string Guide = "docs/quality/VERIFICATION.md";

  private string _text = "";
  private List<Dictionary<string, string>> _rows = [];
  private List<string> _errors = [];

  /// <summary>The guide as the repository has it.</summary>
  [Given("^docs/quality/VERIFICATION.md after the change$")]
  public void Guide_AfterTheChange() => this._text = Read(Guide);

  /// <summary>A copy of the guide whose row names no evidence class: the class cell is emptied.</summary>
  [Given("^a fixture copy whose row \"([^\"]+)\" names no evidence class$")]
  public void CopyWithoutClass(string boundary) {
    var text = Read(Guide);
    var row = Regex.Match(text, @"(?m)^\| " + Regex.Escape(boundary) + @" \|.*$");
    Assert.That(row.Success, Is.True, boundary);
    var cells = row.Value.Split('|');
    cells[4] = " ";
    this._text = text.Replace(row.Value, string.Join('|', cells));
  }

  /// <summary>Reads the table and checks it.</summary>
  [When("^the chain table is read$")]
  public void TableIsRead() {
    this._rows = VerificationChainRows(this._text);
    this._errors = VerificationChainErrors(this._text);
  }

  /// <summary>The six boundaries, in order.</summary>
  [Then("^it has the rows (.+)$")]
  public void HasTheRows(string list) {
    var expected = Regex.Matches(list, "\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
    Assert.That(this._rows.Select(row => row["Boundary"]), Is.EqualTo(expected));
  }

  /// <summary>No row lacks a check or a class.</summary>
  [Then("^every row names a check and one of (.+)$")]
  public void EveryRowHasCheckAndClass(string list) {
    var classes = Regex.Matches(list, "\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
    Assert.That(classes, Is.EqualTo(EvidenceClasses));
    Assert.That(this._errors, Is.Empty);
  }

  /// <summary>The one finding names the row whose class was emptied.</summary>
  [Then("^the check names that row$")]
  public void NamesThatRow() => Assert.That(this._errors, Is.EqualTo(new[] { "row 'optimized→legalized' names no evidence class" }));

}
