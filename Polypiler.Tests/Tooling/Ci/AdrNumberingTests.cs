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

}
