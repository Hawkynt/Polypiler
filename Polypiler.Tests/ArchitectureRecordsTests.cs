using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Tooling.Ci;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests;

/// <summary>
/// The decision records on recognition and selection (ADR 0400, #2193) and on capability levels
/// (ADR 0302, #2198), and the dimensions of a target profile in TARGETS.md (#2199).
/// </summary>
[TestFixture]
public sealed class ArchitectureRecordsTests {

  /// <summary>The dimensions of a target profile, in the order TARGETS.md lists them.</summary>
  public static readonly string[] Dimensions = [
    "Language/version", "Execution model", "ISA", "CPU extensions", "OS/environment", "ABI", "Resource limits", "Semantic contract", "Objective"
  ];

  /// <summary>The six capability levels of ADR 0302.</summary>
  public static readonly string[] Levels = ["Representable", "Native", "Legalizable", "Profitable", "Feasible", "Observable"];

  private const string ProfileHeading = "Target profile is a tuple";

  [TestCase("0400-recognition-and-selection.md", "recognition", 2193, "proposed")]
  [TestCase("0302-capability-levels.md", "legalization", 2198, "accepted")]
  public void Record_IsInItsArea_AndIndexedWithItsStatus(string file, string area, int issue, string status) {
    Assert.That(ReadLf("docs/adr/" + file), Does.Match(@"\A[^\n]*\n\nArea: " + area + "\n"));
    var row = Regex.Match(ReadLf("docs/adr/README.md"), @"(?m)^\| \[\d{4}\]\(" + Regex.Escape(file) + @"\) \|[^|]+\| (?<status>[^|]+) \| (?<issue>[^|]+) \|$");
    Assert.That(row.Success, file);
    Assert.That(row.Groups["status"].Value.Trim(), Is.EqualTo(status));
    Assert.That(ReadLf("docs/adr/" + file), Does.Contain($"\n| Status | {status} |\n"));
    Assert.That(row.Groups["issue"].Value, Does.Contain($"[#{issue}]"));
    Assert.That(AdrNumbering.Check(Root), Is.Empty);
  }

  [TestCase("docs/adr/0400-recognition-and-selection.md")]
  [TestCase("docs/adr/0302-capability-levels.md")]
  [TestCase("docs/adr/README.md")]
  [TestCase("docs/architecture/PIPELINE.md")]
  [TestCase("docs/architecture/SEMANTIC-RECOVERY.md")]
  [TestCase("docs/architecture/TARGETS.md")]
  [TestCase("spec/targets/README.md")]
  public void ChangedDocument_LinksResolve(string path) => Assert.That(LinkErrors(path, ReadLf(path)), Is.Empty);

  [Test]
  public void Guides_PointAtTheRecord_AndDropTheGateSentence() {
    var pipeline = ReadLf("docs/architecture/PIPELINE.md");
    Assert.That(pipeline, Does.Not.Contain("does not apply; `--explain-opt` reports it as"));
    Assert.That(pipeline, Does.Contain("../adr/0400-recognition-and-selection.md"));
    Assert.That(ReadLf("docs/architecture/SEMANTIC-RECOVERY.md"), Does.Contain("../adr/0400-recognition-and-selection.md"));
  }

  [Test]
  public void Targets_NamesTheSixLevels_AndLinksTheRecord() {
    var targets = ReadLf("docs/architecture/TARGETS.md");
    Assert.That(Headings(targets), Is.SupersetOf(Levels));
    Assert.That(targets, Does.Contain("../adr/0302-capability-levels.md"));
  }

  [Test]
  public void Targets_ListsEveryDimension_Once() {
    var rows = TableRows(ReadLf("docs/architecture/TARGETS.md"), ProfileHeading);
    Assert.That(RowErrors(rows, Dimensions), Is.Empty);
    Assert.That(rows, Is.EqualTo(Dimensions));
  }

  /// <summary>Test design 5 of #2199: every dimension is stated for the source and for the target, or marked N/A with a reason.</summary>
  [Test]
  public void SourceProfile_StatesEveryDimension_ForBothSides() {
    var targets = ReadLf("docs/architecture/TARGETS.md");
    Assert.That(TableRows(targets, "The source is a profile too"), Is.EqualTo(Dimensions));
    var section = targets[targets.IndexOf("### The source is a profile too", StringComparison.Ordinal)..];
    foreach (var dimension in Dimensions) {
      var cells = Regex.Match(section, @"(?m)^\| " + Regex.Escape(dimension) + @" \|(?<source>[^|]+)\|(?<target>[^|]+)\|$");
      Assert.That(cells.Success, dimension);
      foreach (var cell in new[] { cells.Groups["source"].Value.Trim(), cells.Groups["target"].Value.Trim() }) {
        Assert.That(cell, Is.Not.Empty, dimension);
        // A side the dimension does not apply to says why.
        Assert.That(cell, Is.Not.EqualTo("N/A"), dimension);
      }
    }
  }

  [Test]
  public void TargetYaml_HostByteOrder_IsExplainedAsTheRuntimesOrder() {
    Assert.That(ReadLf("docs/architecture/TARGETS.md"), Does.Contain("byteOrder: host").And.Contain("never means the machine Polypiler runs on"));
    Assert.That(ReadLf("spec/targets/README.md"), Does.Contain("It never names the machine Polypiler runs on"));
  }

  [Test]
  public void RowErrors_NameAMissingRow() {
    var text = ReadLf("docs/architecture/TARGETS.md");
    var without = Regex.Replace(text, @"(?m)^\| Semantic contract \|[^\n]*\n", "", RegexOptions.None, TimeSpan.FromSeconds(1));
    Assert.That(without, Is.Not.EqualTo(text));
    Assert.That(RowErrors(TableRows(without, ProfileHeading), Dimensions), Is.EqualTo(new[] { "missing row Semantic contract" }));
  }

  [Test]
  public void RowErrors_NameADuplicateRow() {
    var text = ReadLf("docs/architecture/TARGETS.md");
    var abi = Regex.Match(text, @"(?m)^\| ABI \|[^\n]*\n").Value;
    var twice = text.Replace(abi, abi + abi, StringComparison.Ordinal);
    Assert.That(RowErrors(TableRows(twice, ProfileHeading), Dimensions), Is.EqualTo(new[] { "duplicate row ABI" }));
  }

  [TestCase("# Other\n\n| a | b |\n|---|---|\n| x | y |\n", TestName = "TableRows_WithoutTheHeading_AreEmpty")]
  [TestCase("## Target profile is a tuple\n\nNo table.\n\n## Next\n\n| a | b |\n|---|---|\n| x | y |\n", TestName = "TableRows_OfAHeadingWithoutTable_AreEmpty")]
  [TestCase("## Target profile is a tuple\n\nNo table at all.\n", TestName = "TableRows_OfAHeadingAtTheEnd_AreEmpty")]
  public void TableRows_WithoutATable(string markdown) => Assert.That(TableRows(markdown, ProfileHeading), Is.Empty);

  [Test]
  public void TableRows_EndAtTheFirstLineThatIsNoRow()
    => Assert.That(TableRows("## Target profile is a tuple\r\n\r\n| a | b |\r\n|---|---|\r\n| ISA | y |\r\n\r\n| ABI | z |\r\n", ProfileHeading), Is.EqualTo(new[] { "ISA" }));

  [Test]
  public void LinkErrors_NameADanglingLink()
    => Assert.That(LinkErrors("docs/architecture/TARGETS.md", "[gone](missing.md)"), Is.EqualTo(new[] { "docs/architecture/TARGETS.md -> missing.md" }));

}
