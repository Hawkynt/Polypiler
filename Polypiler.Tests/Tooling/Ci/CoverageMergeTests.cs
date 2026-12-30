using System.IO;
using NUnit.Framework;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Commands;

namespace Polypiler.Tests.Tooling.Ci;

/// <summary><c>polypiler-tooling ci coverage</c>: the merge of the coverage shards' reports and the gate on it (#1779).</summary>
[TestFixture]
public sealed class CoverageMergeTests {

  /// <summary>One method of one class with a line hit or not and a branch hit or not.</summary>
  private static string Report(string method, int lineHits, int branchHits, string line = "10", int offset = 4)
    => $$"""
      { "M.dll": { "/src/A.cs": { "N.A": { "{{method}}": {
        "Lines": { "{{line}}": {{lineHits}} },
        "Branches": [ { "Line": 10, "Offset": {{offset}}, "EndOffset": 9, "Path": 0, "Ordinal": 0, "Hits": {{branchHits}} } ]
      } } } } }
      """;

  [Test]
  public void Merge_CountsWhatAnyShardRan_AndEachPlaceOnce() {
    var totals = CoverageMerge.Merge([("a", Report("F()", 3, 0)), ("b", Report("F()", 0, 2)), ("c", Report("F()", 0, 0, "11", 5))]);
    Assert.That(totals, Is.EqualTo(new CoverageTotals(1, 2, 1, 2)));
  }

  [Test]
  public void Merge_OneReport_IsItsOwnTotals()
    => Assert.That(CoverageMerge.Merge([("a", Report("F()", 0, 0))]), Is.EqualTo(new CoverageTotals(0, 1, 0, 1)));

  [Test]
  public void Merge_PlacesOfOtherMethods_AreOtherPlaces()
    => Assert.That(CoverageMerge.Merge([("a", Report("F()", 1, 1)), ("b", Report("G()", 0, 0))]), Is.EqualTo(new CoverageTotals(1, 2, 1, 2)));

  [TestCase("{", "not valid JSON")]
  [TestCase("[]", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": [] }""", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": { "f": { "c": { "m": 1 } } } }""", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": { "f": { "c": { "m": { "Branches": [] } } } } }""", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": { "f": { "c": { "m": { "Lines": [], "Branches": [] } } } } }""", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": { "f": { "c": { "m": { "Lines": {} } } } } }""", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": { "f": { "c": { "m": { "Lines": {}, "Branches": {} } } } } }""", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": { "f": { "c": { "m": { "Lines": { "1": "x" }, "Branches": [] } } } } }""", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": { "f": { "c": { "m": { "Lines": {}, "Branches": [ 1 ] } } } } }""", "not a coverlet JSON report")]
  [TestCase("""{ "M.dll": { "f": { "c": { "m": { "Lines": {}, "Branches": [ { "Line": 1 } ] } } } } }""", "not a coverlet JSON report")]
  public void Merge_NoCoverletReport_IsAnEnvironmentError(string json, string reason) {
    var exception = Assert.Throws<CiEnvironmentException>(() => CoverageMerge.Merge([("shard/coverage.json", json)]))!;
    Assert.That((exception.Diagnostic.Code, exception.Diagnostic.Message), Is.EqualTo(("PLY0004", $"'shard/coverage.json' cannot be read: {reason}")));
  }

  [Test]
  public void Merge_ABranchWithoutItsPlace_IsCountedByWhatItHas()
    => Assert.That(CoverageMerge.Merge([("a", """{ "M.dll": { "f": { "c": { "m": { "Lines": {}, "Branches": [ { "Hits": 1 } ] } } } } }""")]), Is.EqualTo(new CoverageTotals(0, 0, 1, 1)));

  /// <summary>Test design 3: on the minimum, just below it, and nothing to cover.</summary>
  [TestCase(95, 100, "95", true)]
  [TestCase(949, 1000, "95", false)]
  [TestCase(949, 1000, "94.9", true)]
  [TestCase(94999, 100000, "95", false)]
  [TestCase(0, 0, "100", true)]
  public void Reaches_IsExact(int covered, int valid, string minimum, bool expected)
    => Assert.That(CoverageTotals.Reaches(covered, valid, decimal.Parse(minimum, System.Globalization.CultureInfo.InvariantCulture)), Is.EqualTo(expected));

  [TestCase(94999, 100000, "94.99")]
  [TestCase(95, 100, "95.00")]
  [TestCase(0, 0, "100.00")]
  [TestCase(1, 3, "33.33")]
  public void Percent_IsCutNotRounded(int covered, int valid, string expected)
    => Assert.That(CoverageTotals.Percent(covered, valid), Is.EqualTo(expected));

  private static (int ExitCode, string Output, string Error) Invoke(string currentDirectory, params string[] args) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = CiCommand.Run(args, output, error, currentDirectory);
    return (exitCode, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
  }

  private static CiTree Shards(params string[] reports) {
    var tree = new CiTree();
    for (var index = 0; index < reports.Length; ++index)
      tree.Write($"coverage/coverage-shard-{index}/run/coverage.json", reports[index]);
    return tree;
  }

  [Test]
  public void Coverage_AtTheMinimum_Passes() {
    using var tree = Shards(Report("F()", 1, 0), Report("F()", 0, 1));
    Assert.That(Invoke(tree.Root, "coverage", "--reports", "coverage", "--shards", "2"),
      Is.EqualTo((0, "2 reports merged\nlines: 1/1 = 100.00 % (minimum 95 %)\nbranches: 1/1 = 100.00 % (minimum 95 %)\n", "")));
  }

  /// <summary>Test design 3: below either minimum fails, and both are named.</summary>
  [Test]
  public void Coverage_BelowTheMinimum_Fails() {
    using var tree = Shards(Report("F()", 1, 0), Report("G()", 0, 0));
    Assert.That(Invoke(tree.Root, "coverage", "--reports", "coverage", "--min-line", "50", "--min-branch", "0.5"),
      Is.EqualTo((1, "2 reports merged\nlines: 1/2 = 50.00 % (minimum 50 %)\nbranches: 0/2 = 0.00 % (minimum 0.5 %)\n::error::branches coverage 0.00 % is below 0.5 %\n", "")));
  }

  /// <summary>Test design 2: a shard that did not report fails the gate and says so.</summary>
  [Test]
  public void Coverage_AShardMissing_Fails() {
    using var tree = Shards(Report("F()", 1, 1));
    Assert.That(Invoke(tree.Root, "coverage", "--reports", "coverage", "--shards", "2"),
      Is.EqualTo((1, "", "polypiler-tooling: error PLY0075: expected 2 coverage reports below 'coverage', found 1: a shard did not report\n")));
  }

  [Test]
  public void Coverage_NoReport_IsAnEnvironmentError() {
    using var tree = new CiTree();
    Assert.That(Invoke(tree.Root, "coverage", "--reports", "coverage"),
      Is.EqualTo((1, "", "polypiler-tooling: error PLY0004: 'coverage' cannot be read: no coverage.json below it\n")));
  }

  [Test]
  public void Coverage_AnUnreadableReport_NamesIt() {
    using var tree = Shards("{");
    Assert.That(Invoke(tree.Root, "coverage", "--reports", "coverage"),
      Is.EqualTo((1, "", "polypiler-tooling: error PLY0004: 'coverage/coverage-shard-0/run/coverage.json' cannot be read: not valid JSON\n")));
  }

  [TestCase(new[] { "coverage" }, "ci coverage needs '--reports <dir>'")]
  [TestCase(new[] { "coverage", "--reports", "c", "--min-line", "101" }, "'--min-line' and '--min-branch' take a percentage from 0 to 100")]
  [TestCase(new[] { "coverage", "--reports", "c", "--min-branch", "-1" }, "'--min-line' and '--min-branch' take a percentage from 0 to 100")]
  [TestCase(new[] { "coverage", "--reports", "c", "--min-line", "x" }, "'--min-line' and '--min-branch' take a percentage from 0 to 100")]
  [TestCase(new[] { "coverage", "--reports", "c", "--shards", "0" }, "'--shards' takes a count of at least 1")]
  [TestCase(new[] { "coverage", "--reports", "c", "--shards", "+2" }, "'--shards' takes a count of at least 1")]
  [TestCase(new[] { "coverage", "--root", "." }, "unknown option '--root'")]
  public void Coverage_CommandLineNotUnderstood_IsAUsageError(string[] args, string message)
    => Assert.That(Invoke(CiTesting.Tree("audit-ok"), args), Is.EqualTo((2, "", $"polypiler-tooling: error PLY0003: {message}\n")));

}
