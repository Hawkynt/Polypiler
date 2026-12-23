using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/adr-instruction-descriptions.feature</c> (#2225): ADR 0500 is
/// numbered and indexed, its agreement table has one row per documented 6502 opcode with a result for every
/// comparison, and <see cref="AdrNumbering"/> refuses a native record outside the block 0500–0599.
/// </summary>
[Binding, Scope(Feature = "The instruction-description record")]
public sealed class AdrInstructionDescriptionsSteps(ScenarioWorkspace workspace) {

  private const string Record = "docs/adr/0500-instruction-descriptions.md";

  private string _root = Root;
  private IReadOnlyList<string> _problems = [];

  /// <summary>The record exists and states its area.</summary>
  [Given("^docs/adr holds the record with \"([^\"]+)\"$")]
  public void RecordWithArea(string area) => Assert.That(Read(Record).ReplaceLineEndings("\n"), Does.Contain("\n" + area + "\n"));

  /// <summary>Checks the numbering of every record of the repository.</summary>
  [When("^AdrNumbering.Check runs over the (repository|fixture)$")]
  public void NumberingRuns(string tree) => this._problems = [.. AdrNumbering.Check(tree == "fixture" ? this._root : Root).Select(problem => $"{problem.Code}: {problem.Message}")];

  /// <summary>No record breaks the rule.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoProblem() => Assert.That(this._problems, Is.Empty);

  /// <summary>One row per documented opcode, in opcode order, each with the four results.</summary>
  [Then("^its evidence folder lists all (\\d+) documented 6502 opcodes with agreement results$")]
  public void AgreementTable(int count) {
    var rows = Read("docs/adr/evidence/0500/agreement.tsv").ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line.Split('\t')).ToList();
    Assert.That(rows, Has.Count.EqualTo(count));
    Assert.That(rows.Select(row => row[0]), Is.EqualTo(OpcodeTable.Documented.Select(info => $"0x{info.Opcode:X2}")));
    Assert.That(rows.Select(row => row[1]), Is.EqualTo(OpcodeTable.Documented.Select(info => info.Mnemonic.ToString())));
    Assert.That(rows.All(row => row.Length == 7 && row.Skip(3).All(result => result.Length > 0)), Is.True);
  }

  /// <summary>A tree holding one record numbered in the wrong block.</summary>
  [Given("^a fixture record (\\d{4}) with \"([^\"]+)\"$")]
  public void FixtureRecord(string number, string area) {
    workspace.Write($"adr/docs/adr/{number}-wrong-block.md", $"# ADR {number} - Wrong block\n\n{area}\n");
    workspace.Write("adr/docs/adr/README.md", $"| [{number}]({number}-wrong-block.md) | Wrong block |\n");
    this._root = Path.Combine(workspace.Path, "adr");
  }

  /// <summary>The record is refused for its block.</summary>
  [Then("^it reports PLY0075$")]
  public void Refused() => Assert.That(this._problems, Has.Some.StartsWith("PLY0075: ADR file 0450-wrong-block.md lies outside the block 0500"));

}
