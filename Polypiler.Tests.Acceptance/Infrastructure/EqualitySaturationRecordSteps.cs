using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infrastructure;

/// <summary>
/// The steps of <c>tests/features/infra/adr-equality-saturation.feature</c>: the record on equality
/// saturation (ADR 0304) is numbered in the optimization block, indexed, and its evidence gives the work
/// units of both prototypes for every prototype fixture; a second record with a number in use is refused.
/// </summary>
[Binding, Scope(Feature = "The equality-saturation record")]
public sealed class EqualitySaturationRecordSteps : IDisposable {

  private string _record = "";
  private DirectoryInfo? _fixture;
  private IReadOnlyList<Diagnostic> _problems = [];

  /// <summary>The record on equality saturation, whose line after the title names its area.</summary>
  [Given("""^docs/adr holds the record with "([^"]+)"$""")]
  public void RecordWithArea(string area) {
    var records = Directory.GetFiles(Path.Combine(Root, "docs/adr"), "*-equality-saturation.md");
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
  /// The saturation table of the evidence has, for every fixture of <c>tests/fixtures/prototype</c> and
  /// <c>wide</c>, a row of the egg-style engine and one of the aegraph, each with its work units.
  /// </summary>
  [Then("^its evidence lists the work units of both prototypes for every fixture$")]
  public void EvidenceListsWorkUnits() {
    var number = this._record[..4];
    var table = Read($"docs/adr/evidence/{number}/saturation.md").Split('\n');
    var folder = Path.Combine(Root, "tests", "fixtures", "prototype");
    var fixtures = Directory.GetFiles(folder, "*.cs").Concat(Directory.GetFiles(Path.Combine(folder, "wide"), "*.cs"))
      .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/')[..^3])
      .ToArray();
    Assert.That(fixtures, Is.Not.Empty);
    Assert.Multiple(() => {
      foreach (var fixture in fixtures)
        foreach (var (engine, offset) in new[] { ("egg-style", 0), ("aegraph", 1) })
          Assert.That(WorkUnits(table, fixture, offset, engine), Is.GreaterThan(0), $"{fixture}, {engine}");
    });
  }

  /// <summary>The work units in the row of an engine: the fixture's own row, or the one after it.</summary>
  private static long WorkUnits(string[] table, string fixture, int offset, string engine) {
    var at = Array.FindIndex(table, line => line.StartsWith($"| {fixture} |", StringComparison.Ordinal));
    if (at < 0 || at + offset >= table.Length)
      return -1;
    var cells = table[at + offset].Split('|').Select(cell => cell.Trim()).ToArray();
    // | Fixture | Roots | Term nodes | Engine | Stop | E-nodes | Classes/values | Work units | ...
    return cells.Length > 8 && cells[4] == engine && long.TryParse(cells[8], out var work) ? work : -1;
  }

  /// <summary>A repository of two indexed records that both take the number 0300.</summary>
  [Given("^a fixture repository with a second record 0300$")]
  public void DuplicateNumber() {
    this._fixture = Directory.CreateTempSubdirectory("polypiler-adr-");
    var adr = Directory.CreateDirectory(Path.Combine(this._fixture.FullName, "docs", "adr")).FullName;
    File.WriteAllText(Path.Combine(adr, "0300-static-types-first.md"), "# ADR 0300 - Static types first\n\nArea: de-dynamicization\n");
    File.WriteAllText(Path.Combine(adr, "0300-second.md"), "# ADR 0300 - Second\n\nArea: optimization\n");
    File.WriteAllText(Path.Combine(adr, "README.md"), "| [0300](0300-static-types-first.md) | One |\n| [0300](0300-second.md) | Two |\n");
  }

  /// <summary>Checks the numbering rule over the fixture.</summary>
  [When("^AdrNumbering.Check runs over the fixture$")]
  public void FixtureIsChecked() => this._problems = AdrNumbering.Check(this._fixture!.FullName);

  /// <summary>The fixture is refused for the number both records use, and for nothing else.</summary>
  [Then("^it reports PLY0075$")]
  public void Refused() => Assert.That(
    this._problems.Select(problem => $"{problem.Code}: {problem.Message}"),
    Is.EqualTo(new[] { "PLY0075: ADR number 0300 is used by 0300-second.md and 0300-static-types-first.md" }));

  /// <summary>Removes the fixture repository.</summary>
  public void Dispose() => this._fixture?.Delete(true);

}
