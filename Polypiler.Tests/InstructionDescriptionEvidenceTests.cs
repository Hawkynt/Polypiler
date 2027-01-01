using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.MachineSemantics.Mos6502;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests;

/// <summary>
/// The agreement table of ADR 0500 (#2225, test design 3 and 4): the first and the last documented opcode,
/// and one opcode of every addressing mode, agree with every oracle the experiment compared them with.
/// </summary>
[TestFixture]
public sealed class InstructionDescriptionEvidenceTests {

  private static string[][] Rows() => [.. Read("docs/adr/evidence/0500/agreement.tsv").ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line.Split('\t'))];

  private static bool Agrees(string[] row)
    => row[3] == "agree" && row[4] == "agree" && (row[5].StartsWith("n/a", StringComparison.Ordinal) || row[5] == "200/200") && row[6] is "200/200" or "100/100";

  [TestCase("0x00", "BRK")]
  [TestCase("0xFE", "INC")]
  public void BoundaryOpcode_Agrees(string opcode, string mnemonic) {
    var row = Rows().Single(row => row[0] == opcode);
    Assert.That(row[1], Is.EqualTo(mnemonic));
    Assert.That(Agrees(row), Is.True, string.Join(" ", row));
  }

  /// <summary>The modes the NMOS table uses; the experiment did not cover the three of the 65C02 (#1029), which its decoder tests check.</summary>
  private static AddressingMode[] NmosModes() => [.. OpcodeTable.Documented.Select(info => info.Mode).Distinct().Order()];

  [Test]
  public void NmosModes_AreThirteen() => Assert.That(NmosModes(), Has.Length.EqualTo(13));

  [TestCaseSource(nameof(NmosModes))]
  public void EveryAddressingMode_HasAnAgreeingOpcode(AddressingMode mode) {
    var name = char.ToLowerInvariant(mode.ToString()[0]) + mode.ToString()[1..];
    Assert.That(Rows().Where(row => row[2] == name).Any(Agrees), Is.True, name);
  }

  [Test]
  public void EveryDocumentedOpcode_Agrees() => Assert.That(Rows().Where(row => !Agrees(row)).Select(row => row[0]), Is.Empty);

  [Test]
  public void AdcAndSbc_HaveNoHandWrittenComparison()
    => Assert.That(Rows().Where(row => row[5].StartsWith("n/a", StringComparison.Ordinal)).Select(row => row[1]).Distinct(), Is.EquivalentTo(new[] { Mnemonic.ADC.ToString(), Mnemonic.SBC.ToString() }));

}
