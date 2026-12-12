using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infrastructure;

/// <summary>
/// The steps of <c>tests/features/infra/adr-batch-runtime-primitives.feature</c>: the record on the
/// primitives of the DOS Batch runtime (ADR 0303) is numbered in the legalization block, indexed, and its
/// evidence gives the size and run time of every option for every kernel of the dos622 backend feature;
/// an evidence folder without its record is refused.
/// </summary>
[Binding, Scope(Feature = "The Batch runtime record")]
public sealed class BatchRuntimeRecordSteps : IDisposable {

  private const string Kernels = "tests/features/lang/batch/be-batch-dos622.feature";
  private static readonly string[] Options = ["baseline", "option 1", "option 2"];

  private string _record = "";
  private DirectoryInfo? _fixture;
  private IReadOnlyList<Diagnostic> _problems = [];

  /// <summary>The record on the Batch runtime, whose line after the title names its area.</summary>
  [Given("""^docs/adr holds the record with "([^"]+)"$""")]
  public void RecordWithArea(string area) {
    var records = Directory.GetFiles(Path.Combine(Root, "docs/adr"), "*-batch-runtime-primitives.md");
    Assert.That(records, Has.Length.EqualTo(1));
    this._record = Path.GetFileName(records[0]);
    var lines = File.ReadAllLines(records[0]).Where(line => line.Length > 0).ToArray();
    Assert.That(lines[1], Is.EqualTo(area));
  }

  /// <summary>Checks the numbering rule over the whole repository.</summary>
  [When("^AdrNumbering.Check runs over the repository$")]
  public void RepositoryIsChecked() => this._problems = AdrNumbering.Check(Root);

  /// <summary>No record breaks the numbering rule.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoProblem() => Assert.That(this._problems.Select(problem => $"{problem.Code}: {problem.Message}"), Is.Empty);

  /// <summary>
  /// The fixture table of the evidence has, for every kernel of the dos622 backend feature and every
  /// option, the bytes of the script and its run time under <c>cmd</c> and <c>dosbox-x</c>.
  /// </summary>
  [Then("^the evidence lists script size and run time per option for every Batch fixture$")]
  public void EvidenceListsSizeAndTime() {
    var kernels = Regex.Matches(Read(Kernels).ReplaceLineEndings("\n"), @"(?m)^\s*\| (?<kernel>[a-z][a-z ]+[a-z])\s+\| [0-9A-F]{8} \|$")
      .Select(match => match.Groups["kernel"].Value).ToArray();
    Assert.That(kernels, Has.Length.GreaterThanOrEqualTo(7));
    var rows = Read($"docs/adr/evidence/{this._record[..4]}/fixtures.md").Split('\n')
      .Where(line => line.StartsWith('|')).Skip(2)
      .Select(line => line.Split('|').Select(cell => cell.Trim()).ToArray())
      .ToArray();
    // | Fixture | Option | Lines | Bytes | Longest line | Environment bytes | Commands | cmd s | dosbox-x s | Output |
    Assert.Multiple(() => {
      foreach (var kernel in kernels)
        foreach (var option in Options) {
          var row = rows.FirstOrDefault(cells => cells.Length > 9 && cells[1] == kernel && cells[2] == option);
          Assert.That(row, Is.Not.Null, $"{kernel}, {option}");
          if (row is null)
            continue;
          Assert.That(int.TryParse(row[4], NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) && bytes > 0, Is.True, $"bytes of {kernel}, {option}");
          Assert.That(row[8], Does.Match(@"^\d+\.\d+( \(wrong output\))?$"), $"cmd time of {kernel}, {option}");
          Assert.That(row[9], Does.Match(@"^\d+\.\d+( \(wrong output\))?$"), $"dosbox-x time of {kernel}, {option}");
        }
    });
  }

  /// <summary>A repository with one record and an evidence folder of a number no record has.</summary>
  [Given("""^a fixture docs/adr/evidence/(\d{4})/ with no record \1$""")]
  public void EvidenceWithoutRecord(string number) {
    this._fixture = Directory.CreateTempSubdirectory("polypiler-adr-");
    var adr = Directory.CreateDirectory(Path.Combine(this._fixture.FullName, "docs", "adr")).FullName;
    File.WriteAllText(Path.Combine(adr, "0301-one.md"), "# ADR 0301 - One\n\nArea: legalization\n");
    File.WriteAllText(Path.Combine(adr, "README.md"), "| [0301](0301-one.md) | One |\n");
    var evidence = Directory.CreateDirectory(Path.Combine(adr, "evidence", number)).FullName;
    File.WriteAllText(Path.Combine(evidence, "measurements.md"), "| a |\n");
  }

  /// <summary>Checks the numbering rule over the fixture.</summary>
  [When("^AdrNumbering.Check runs over the fixture$")]
  public void FixtureIsChecked() => this._problems = AdrNumbering.Check(this._fixture!.FullName);

  /// <summary>The fixture is refused for its evidence folder, and for nothing else.</summary>
  [Then("^it reports PLY0075$")]
  public void Refused() => Assert.That(
    this._problems.Select(problem => $"{problem.Code}: {problem.Message}"),
    Is.EqualTo(new[] { "PLY0075: docs/adr/evidence/0350 holds the evidence of no record: there is no record 0350" }));

  /// <summary>Removes the fixture repository.</summary>
  public void Dispose() => this._fixture?.Delete(true);

}
