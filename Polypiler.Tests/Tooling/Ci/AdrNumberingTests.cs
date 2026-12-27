using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Ci;

namespace Polypiler.Tests.Tooling.Ci;

/// <summary>The numbering rule of the decision records under <c>docs/adr</c>.</summary>
[TestFixture]
public sealed class AdrNumberingTests {

  private static string[] Check(CiTree tree) => [.. AdrNumbering.Check(tree.Root).Select(problem => $"{problem.Code}: {problem.Message}")];

  [Test]
  public void Repository_FollowsTheRule() => Assert.That(AdrNumbering.Check(PrototypeFixture.RepositoryRoot), Is.Empty);

  /// <summary>Test design 18: no folder, and a single record.</summary>
  [Test]
  public void NoFolder_And_OneRecord_AreFine() {
    using var tree = new CiTree();
    Assert.That(Check(tree), Is.Empty);
    tree.Write("docs/adr/0001-one.md", "# ADR 0001 - One\n\nArea: Foundation\n").Write("docs/adr/README.md", "| [0001](0001-one.md) | One |\n");
    Assert.That(Check(tree), Is.Empty);
  }

  /// <summary>The catalogue block takes its area in either spelling.</summary>
  [TestCase("catalogue")]
  [TestCase("catalog")]
  public void CatalogueRecord_InEitherSpelling_IsFine(string area) {
    using var tree = new CiTree();
    tree.Write("docs/adr/0030-one.md", $"# ADR 0030 - One\n\nArea: {area}\n").Write("docs/adr/README.md", "| [0030](0030-one.md) | One |\n");
    Assert.That(Check(tree), Is.Empty);
  }

  /// <summary>
  /// The ends of the foundation and the analysis blocks (#2214 and #2219, test design 3): the last number of
  /// a block is accepted, and the first number of the next block refused for the same area.
  /// </summary>
  [TestCase("0029", "foundation", true)]
  [TestCase("0030", "foundation", false)]
  [TestCase("0200", "analysis", true)]
  [TestCase("0299", "analysis", true)]
  [TestCase("0300", "analysis", false)]
  public void BlockEnd_IsTheLastNumberOfItsArea(string number, string area, bool accepted) {
    using var tree = new CiTree();
    tree.Write($"docs/adr/{number}-edge.md", $"# ADR {number} - Edge\n\nArea: {area}\n").Write("docs/adr/README.md", $"| [{number}]({number}-edge.md) | Edge |\n");
    Assert.That(Check(tree), accepted ? Is.Empty : Has.Some.Contains($"{number}-edge.md lies outside the block"));
  }

  [TestCase("docs/adr/1-short.md", "# ADR\n\nArea: foundation\n", "PLY0075: ADR file 1-short.md does not follow <nnnn>-<slug>.md")]
  [TestCase("docs/adr/0002-two.md", "# ADR 0002\n\nThe decision.\n", "PLY0075: ADR file 0002-two.md has no line 'Area: <area>' after its title")]
  [TestCase("docs/adr/0002-two.md", "# ADR 0002\n\nArea: weather\n", "PLY0075: ADR file 0002-two.md names the unknown area 'weather'")]
  [TestCase("docs/adr/0100-ir.md", "# ADR 0100\nArea: ir\n", "PLY0075: ADR file 0100-ir.md is not listed in docs/adr/README.md")]
  public void Record_BreakingTheRule_IsReported(string file, string text, string problem) {
    using var tree = new CiTree();
    tree.Write(file, text);
    Assert.That(Check(tree), Does.Contain(problem));
  }

  /// <summary>
  /// The legalization block of ADR 0301 (#2231, test design 3): its first and last numbers are accepted,
  /// the numbers just outside it are not.
  /// </summary>
  [TestCase(300, true)]
  [TestCase(399, true)]
  [TestCase(299, false)]
  [TestCase(400, false)]
  public void LegalizationRecord_AtTheEdgesOfItsBlock(int number, bool accepted) {
    using var tree = new CiTree();
    var file = $"{number:D4}-edge.md";
    tree.Write($"docs/adr/{file}", $"# ADR {number:D4} - Edge\n\nArea: legalization\n").Write("docs/adr/README.md", $"| [{number:D4}]({file}) | Edge |\n");
    Assert.That(Check(tree), accepted
      ? Is.Empty
      : Is.EqualTo(new[] { $"PLY0075: ADR file {file} lies outside the block 0300–0399 of its area 'legalization'" }));
  }

  /// <summary>The edges of the recognition block and other areas of the legalization block (#2193, #2198): inside accepted, outside refused.</summary>
  [TestCase(301, "legalization", null)]
  [TestCase(399, "optimization", null)]
  [TestCase(400, "recognition", null)]
  [TestCase(499, "recovery", null)]
  [TestCase(500, "recognition", "0400–0499")]
  [TestCase(15, "recognition", "0400–0499")]
  [TestCase(399, "recognition", "0400–0499")]
  public void Record_AtTheEdgeOfItsBlock(int number, string area, string? block) {
    using var tree = new CiTree();
    var file = $"{number:D4}-edge.md";
    tree.Write($"docs/adr/{file}", $"# ADR {number:D4} - Edge\n\nArea: {area}\n").Write("docs/adr/README.md", $"| [{number:D4}]({file}) | Edge |\n");
    Assert.That(Check(tree), block is null ? Is.Empty : Is.EqualTo(new[] { $"PLY0075: ADR file {file} lies outside the block {block} of its area '{area}'" }));
  }

  /// <summary>Two records of one number are one finding that names both (#2198).</summary>
  [Test]
  public void TwoRecords_OfOneNumber_AreReported() {
    using var tree = new CiTree();
    tree.Write("docs/adr/0300-one.md", "# ADR 0300 - One\n\nArea: legalization\n")
      .Write("docs/adr/0300-two.md", "# ADR 0300 - Two\n\nArea: legalization\n")
      .Write("docs/adr/README.md", "| [0300](0300-one.md) | One |\n| [0300](0300-two.md) | Two |\n");
    Assert.That(Check(tree), Is.EqualTo(new[] { "PLY0075: ADR number 0300 is used by 0300-one.md and 0300-two.md" }));
  }

  [Test]
  public void NoIndex_ListsNothing() {
    using var tree = new CiTree();
    tree.Write("docs/adr/0001-one.md", "# ADR 0001\n\nArea: cli\n");
    Assert.That(Check(tree), Is.EqualTo(new[] { "PLY0075: ADR file 0001-one.md is not listed in docs/adr/README.md" }));
  }

  private const string Record0009 = "# ADR 0009 - Tree\n\nArea: foundation\n";

  private static CiTree Superseding(string record, string row0009) {
    var tree = new CiTree();
    tree.Write("docs/adr/0009-tree.md", Record0009).Write("docs/adr/0020-levels.md", record)
      .Write("docs/adr/README.md", $"| [0009](0009-tree.md) | Tree | {row0009} | - |\n| [0020](0020-levels.md) | Levels | accepted | - |\n");
    return tree;
  }

  /// <summary>Test design 1 of #2204: a supersession in part that the index states, in the inline and the table form of the header.</summary>
  [TestCase("# ADR 0020 - Levels\n\nArea: foundation\n\n**Status:** accepted · **Supersedes in part:** [ADR 0009](0009-tree.md) · **Index:** x\n")]
  [TestCase("# ADR 0020 - Levels\n\nArea: foundation\n\n| | |\n| --- | --- |\n| Supersedes in part | [ADR 0009](0009-tree.md) |\n")]
  [TestCase("# ADR 0020 - Levels\n\nArea: foundation\n\nSupersedes in part: ADR 0009\n")]
  public void SupersessionInPart_TheIndexStates_IsFine(string record) {
    using var tree = Superseding(record, "superseded in part by [0020](0020-levels.md)");
    Assert.That(Check(tree), Is.Empty);
  }

  /// <summary>Test design 2 of #2204: the index row of the superseded record was not updated.</summary>
  [Test]
  public void SupersessionInPart_TheIndexDoesNotState_IsReported() {
    using var tree = Superseding("# ADR 0020\n\nArea: foundation\n\nSupersedes in part: ADR 0009\n", "accepted");
    Assert.That(Check(tree), Is.EqualTo(new[] { "PLY0075: record 0020 supersedes 0009 in part, but 0009's index row does not say so" }));
  }

  /// <summary>The index row says "superseded in part by" another record than the one that claims it.</summary>
  [Test]
  public void SupersessionInPart_TheIndexNamesAnotherRecord_IsReported() {
    using var tree = Superseding("# ADR 0020\n\nArea: foundation\n\nSupersedes in part: ADR 0009\n", "superseded in part by [0021](0021-other.md)");
    Assert.That(Check(tree), Does.Contain("PLY0075: record 0020 supersedes 0009 in part, but 0009's index row does not say so"));
  }

  /// <summary>The superseded record exists but has no row in the index at all.</summary>
  [Test]
  public void SupersessionInPart_TheSupersededRecordHasNoRow_IsReported() {
    using var tree = new CiTree();
    tree.Write("docs/adr/0009-tree.md", Record0009).Write("docs/adr/0020-levels.md", "# ADR 0020\n\nArea: foundation\n\nSupersedes in part: ADR 0009\n")
      .Write("docs/adr/README.md", "| [0020](0020-levels.md) | Levels | accepted | - |\n");
    Assert.That(Check(tree), Is.EqualTo(new[] {
      "PLY0075: ADR file 0009-tree.md is not listed in docs/adr/README.md",
      "PLY0075: record 0020 supersedes 0009 in part, but 0009's index row does not say so"
    }));
  }

  /// <summary>Test design 3 of #2204: the superseded record does not exist.</summary>
  [Test]
  public void Supersession_OfAMissingRecord_IsReported() {
    using var tree = Superseding("# ADR 0020\n\nArea: foundation\n\nSupersedes in part: ADR 0099\n", "accepted");
    Assert.That(Check(tree), Is.EqualTo(new[] { "PLY0075: record 0020 supersedes 0099 in part, but there is no record 0099" }));
  }

  /// <summary>Test design 4 of #2204: a record that supersedes nothing adds no finding, and neither does prose after the header.</summary>
  [Test]
  public void RecordSupersedingNothing_AndProseAfterTheHeader_AddNoFinding() {
    using var tree = Superseding("# ADR 0020\n\nArea: foundation\n\n## Context\n\nA later record may say Supersedes in part: ADR 0009.\n", "accepted");
    Assert.That(Check(tree), Is.Empty);
    Assert.That(AdrNumbering.Supersessions("# ADR 0020\n\nArea: foundation\n"), Is.Empty);
  }

  /// <summary>Test design 5 of #2204: a record superseding two records in part has both rows checked.</summary>
  [Test]
  public void SupersessionOfTwoRecords_ChecksBothRows() {
    using var tree = new CiTree();
    tree.Write("docs/adr/0001-one.md", "# ADR 0001\n\nArea: foundation\n").Write("docs/adr/0009-tree.md", Record0009)
      .Write("docs/adr/0020-levels.md", "# ADR 0020\n\nArea: foundation\n\n**Supersedes in part:** [ADR 0001](0001-one.md), [ADR 0009](0009-tree.md) · x\n")
      .Write("docs/adr/README.md", "| [0001](0001-one.md) | One | accepted | - |\n| [0009](0009-tree.md) | Tree | superseded in part by [0020](0020-levels.md) | - |\n| [0020](0020-levels.md) | Levels | accepted | - |\n");
    Assert.That(AdrNumbering.Supersessions(File.ReadAllText(Path.Combine(tree.Root, "docs/adr/0020-levels.md"))), Is.EqualTo(new[] { (1, true), (9, true) }));
    Assert.That(Check(tree), Is.EqualTo(new[] { "PLY0075: record 0020 supersedes 0001 in part, but 0001's index row does not say so" }));
  }

  /// <summary>Test design 6 of #2204: "superseded" and "superseded in part" are each accepted for their own kind only.</summary>
  [TestCase("Supersedes: ADR 0009", "superseded by [0020](0020-levels.md)", "")]
  [TestCase("Supersedes in part: ADR 0009", "superseded in part by [0020](0020-levels.md)", "")]
  [TestCase("Supersedes: ADR 0009", "superseded in part by [0020](0020-levels.md)", "PLY0075: record 0020 supersedes 0009, but 0009's index row does not say so")]
  [TestCase("Supersedes in part: ADR 0009", "superseded by [0020](0020-levels.md)", "PLY0075: record 0020 supersedes 0009 in part, but 0009's index row does not say so")]
  public void SupersessionKinds_AreAcceptedForTheirOwnKind(string claim, string row, string problem) {
    using var tree = Superseding($"# ADR 0020\n\nArea: foundation\n\n{claim}\n", row);
    Assert.That(Check(tree), Is.EqualTo(problem.Length == 0 ? System.Array.Empty<string>() : new[] { problem }));
  }

  /// <summary>A claim repeated in the header is reported once.</summary>
  [Test]
  public void RepeatedClaim_IsReportedOnce() {
    using var tree = Superseding("# ADR 0020\n\nArea: foundation\n\nSupersedes in part: ADR 0009\nSupersedes in part: ADR 0009\n", "accepted");
    Assert.That(Check(tree), Has.Length.EqualTo(1));
  }

  [Test]
  public void Supersessions_OfNull_Throws() => Assert.That(() => AdrNumbering.Supersessions(null!), Throws.ArgumentNullException);

  /// <summary>Test design 1 of #2205: an evidence folder named after an existing record is fine.</summary>
  [Test]
  public void EvidenceFolder_OfAnExistingRecord_IsFine() {
    using var tree = new CiTree();
    tree.Write("docs/adr/0150-dir.md", "# ADR 0150\n\nArea: ir\n").Write("docs/adr/README.md", "| [0150](0150-dir.md) | DIR | accepted | - |\n")
      .Write("docs/adr/evidence/0150/measurements.md", "| x |\n");
    Assert.That(Check(tree), Is.Empty);
  }

  /// <summary>Test design 2 of #2205: an evidence folder without its record, and one not named after a number.</summary>
  [TestCase("docs/adr/evidence/0150/measurements.md", "PLY0075: docs/adr/evidence/0150 holds the evidence of no record: there is no record 0150")]
  [TestCase("docs/adr/evidence/dir/measurements.md", "PLY0075: docs/adr/evidence/dir is not named after the four-digit number of a record")]
  public void EvidenceFolder_WithoutItsRecord_IsReported(string file, string problem) {
    using var tree = new CiTree();
    tree.Write("docs/adr/0001-one.md", "# ADR 0001\n\nArea: foundation\n").Write("docs/adr/README.md", "| [0001](0001-one.md) | One |\n").Write(file, "x\n");
    Assert.That(Check(tree), Is.EqualTo(new[] { problem }));
  }

  /// <summary>A file directly in the evidence folder belongs to no record either.</summary>
  [Test]
  public void EvidenceFile_OutsideARecordFolder_IsReported() {
    using var tree = new CiTree();
    tree.Write("docs/adr/0001-one.md", "# ADR 0001\n\nArea: foundation\n").Write("docs/adr/README.md", "| [0001](0001-one.md) | One |\n").Write("docs/adr/evidence/notes.md", "x\n");
    Assert.That(Check(tree), Is.EqualTo(new[] { "PLY0075: docs/adr/evidence/notes.md is not in a folder named after a record" }));
  }

}
