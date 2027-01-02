using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Report;

namespace Polypiler.Tests.Tooling.Report;

/// <summary>The status table of the README (#4576): what it is made from, and what it may not claim.</summary>
[TestFixture]
public sealed class ReadmeStatusTests {

  private static readonly CapabilityReport _report = new(CapabilityReport.UnknownCommit, 1, [
    new("csharp", "net10.0", "go", "go1.27", GateState.Executed, 1, "x", []),
    new("csharp", "net10.0", "go", "go1.18", GateState.Planned, 0, null, [])
  ]);

  private static readonly CorpusCount[] _counts = [new("csharp", "go", "Codecs", "c.md", 3, 4), new("csharp", "go", "Codecs folders", "c.md", 1, 1), new("csharp", "rust", "Codecs", "c.md", 0, 4)];

  private const string Head = "| `--from` | `--to` | State | Algorithms that pass every test |\n| --- | --- | --- | --- |\n";

  [Test]
  public void TheSummaryAndTheFolders_AreCounted() {
    const string text = """
      # Report

      ## Summary

      | Target | Entries | Translated | Built and run | Every case passes |
      | --- | ---: | ---: | ---: | ---: |
      | csharp | 5 | 4 | 3 | 2 |
      | go | 5 | 5 | 5 | 5 | 1 |

      ## Entries

      | perl | 9 | 9 | 9 | 9 |

      ## Whole folders

      Some words.

      | Folder | Methods | Published / all cases | csharp | go |
      | --- | --- | ---: | --- | --- |
      | `a` | `F` | 1 / 7 | 7 / 7 pass | 6 / 7 pass; F(1 \| 2): expected 1 |
      | `b` | `F` | 1 / 7 | refused: PLY1550: 'a \| b' | 7 / 7 pass |
      | `c` | `F` | 1 / 7 | 7 / 7 pass | does not build |
      """;
    Assert.That(ReadmeStatus.Counts("r.md", "csharp", "R", text.ReplaceLineEndings("\r\n")), Is.EqualTo(new CorpusCount[] {
      new("csharp", "csharp", "R", "r.md", 2, 5), new("csharp", "go", "R", "r.md", 5, 5),
      new("csharp", "csharp", "R folders", "r.md", 2, 3), new("csharp", "go", "R folders", "r.md", 1, 3)
    }));
  }

  [TestCase("")]
  [TestCase("## Summary\n\nnothing\n\n## Whole folders\n\n| Folder | csharp |\n| --- | --- |\n")]
  public void AReportWithoutCounts_HasNone(string text) => Assert.That(ReadmeStatus.Counts("r.md", "csharp", "R", text), Is.Empty);

  [Test]
  public void ThePairsOfBothReports_AreRows()
    => Assert.That(ReadmeStatus.Table(_report, [.. _counts, new("basic", "go", "B", "b.md", 1, 2)]), Is.EqualTo(Head
      + "| `basic` | `go` | planned | 1 of 2 [B](b.md) |\n"
      + "| `csharp` | `go` | executed | 3 of 4 [Codecs](c.md), 1 of 1 [Codecs folders](c.md) |\n"
      + "| `csharp` | `rust` | planned | 0 of 4 [Codecs](c.md) |\n"));

  [Test]
  public void APairNoCorpusRan_SaysSo() => Assert.That(ReadmeStatus.Table(_report, []), Is.EqualTo(Head + "| `csharp` | `go` | executed | — |\n"));

  [TestCase("| `csharp` | `go` | executed | 3 of 4 [Codecs](c.md) |", null, Description = "on the limit")]
  [TestCase("| `csharp` | `go` | compiled | 2 of 4 [Codecs](c.md) |", null, Description = "below it")]
  [TestCase("| `csharp` | `go` | verified | — |", "csharp -> go is shown as 'verified' but the capability report gives 'executed'")]
  [TestCase("| `csharp` | `perl` | parsed | — |", "csharp -> perl is shown as 'parsed' but the capability report gives 'planned'")]
  [TestCase("| `csharp` | `go` | planned | 4 of 4 [Codecs](c.md) |", "csharp -> go is shown with 4 passing algorithms of 'Codecs' but its report counts 3")]
  [TestCase("| `csharp` | `perl` | planned | 1 of 4 [Codecs](c.md) |", "csharp -> perl is shown with the corpus 'Codecs', whose report does not name the target")]
  [TestCase("| `csharp` | `go` | planned | 1 of 4 [Codecs](other.md) |", "whose report does not name the target")]
  [TestCase("| `csharp` | `go` | planned | 1 of 4 [Other](c.md) |", "whose report does not name the target")]
  [TestCase("| `basic` | `go` | planned | 1 of 4 [Codecs](c.md) |", "whose report does not name the target")]
  [TestCase("| `csharp` | `go` | perfect | — |", "cannot be read")]
  [TestCase("| `csharp` | `go` | planned | all of them |", "cannot be read")]
  [TestCase("csharp to go works", "cannot be read")]
  public void ARow_MayNotSayMoreThanTheReports(string row, string? problem)
    => Assert.That(ReadmeStatus.Claims(Head + row + "\n", _report, _counts), problem is null ? Is.Empty : Has.Exactly(1).Contains(problem));

  [Test]
  public void TheGeneratedTable_ClaimsNothingMore() => Assert.That(ReadmeStatus.Claims(ReadmeStatus.Table(_report, _counts), _report, _counts), Is.Empty);

  /// <summary>The README of the repository says no more than its sources; being behind them is the refresh's business.</summary>
  [Test]
  public void TheRepository_ClaimsNothingBeyondItsSources() {
    var root = PrototypeFixture.RepositoryRoot;
    var problems = new List<string>();
    var rows = Directory.GetFiles(Path.Combine(root, SupportMatrixCommand.Directory), "*.md")
      .Select(file => SupportRow.Parse(Path.GetFileNameWithoutExtension(file), Path.GetFileName(file), File.ReadAllText(file), problems)).OfType<SupportRow>().ToArray();
    var (report, counts) = SupportMatrixCommand.Evidence(root);
    var readme = File.ReadAllText(Path.Combine(root, SupportMatrixCommand.Document)).ReplaceLineEndings("\n");
    Assert.That(SupportMatrix.Content(readme, ReadmeStatus.Block), Is.Not.Null.And.Not.Empty);
    Assert.That(problems.Concat(SupportMatrixCommand.Claims(readme, rows, report, counts)), Is.Empty, "run 'polypiler-tooling report support-matrix'");
  }

}
