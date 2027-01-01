using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Prototype.Testing;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>
/// <see cref="OpcodeTable"/> (#1018): the matrix of <c>spec/binary/mos6502/instructions.yaml</c>, its counts
/// per mode, and the cross-check with PB-Compiler's matrix (test design 13).
/// </summary>
[TestFixture]
public sealed class OpcodeTableTests {

  private static readonly string _spec = Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "binary", "mos6502", "instructions.yaml");

  private static YamlSequenceNode Rows() {
    var yaml = new YamlStream();
    using (var reader = File.OpenText(_spec))
      yaml.Load(reader);
    return (YamlSequenceNode)((YamlMappingNode)((YamlMappingNode)yaml.Documents[0].RootNode)["spec"])["instructions"];
  }

  private static string Text(YamlNode row, string key) => ((YamlScalarNode)((YamlMappingNode)row)[key]).Value!;

  [Test]
  public void TheTable_HasEveryByteValueOnce_151Documented() {
    var rows = Rows().ToList();
    Assert.That(rows.Select(row => Text(row, "opcode")), Is.EqualTo(Enumerable.Range(0, 256).Select(value => $"0x{value:X2}")));
    Assert.That(rows.Count(row => Text(row, "documented") == "true"), Is.EqualTo(151));
    Assert.That(OpcodeTable.Documented, Has.Length.EqualTo(151));
  }

  [Test]
  public void TheEmbeddedTable_IsTheSpecDocument() {
    var rows = Rows().Where(row => Text(row, "documented") == "true").ToList();
    Assert.That(OpcodeTable.Documented.Select(info => ($"0x{info.Opcode:X2}", info.Mnemonic.ToString(), info.Mode.ToString(), info.Length.ToString(CultureInfo.InvariantCulture), info.Cycles.ToString(CultureInfo.InvariantCulture), info.Flags)),
      Is.EqualTo(rows.Select(row => (Text(row, "opcode"), Text(row, "mnemonic"), char.ToUpperInvariant(Text(row, "mode")[0]) + Text(row, "mode")[1..], Text(row, "length"), Text(row, "cycles"),
        string.Concat(((YamlSequenceNode)((YamlMappingNode)row)["flags"]).Select(flag => ((YamlScalarNode)flag).Value))))));
  }

  /// <summary>The coverage table of the issue: documented opcodes per mode.</summary>
  [TestCase(AddressingMode.Implied, 25)]
  [TestCase(AddressingMode.Accumulator, 4)]
  [TestCase(AddressingMode.Immediate, 11)]
  [TestCase(AddressingMode.ZeroPage, 21)]
  [TestCase(AddressingMode.ZeroPageX, 16)]
  [TestCase(AddressingMode.ZeroPageY, 2)]
  [TestCase(AddressingMode.Absolute, 23)]
  [TestCase(AddressingMode.AbsoluteX, 15)]
  [TestCase(AddressingMode.AbsoluteY, 9)]
  [TestCase(AddressingMode.Indirect, 1)]
  [TestCase(AddressingMode.IndexedIndirectX, 8)]
  [TestCase(AddressingMode.IndirectIndexedY, 8)]
  [TestCase(AddressingMode.Relative, 8)]
  public void DocumentedOpcodesPerMode(AddressingMode mode, int count) {
    Assert.That(OpcodeTable.Documented.Count(info => info.Mode == mode), Is.EqualTo(count));
    Assert.That(OpcodeTable.Documented.Where(info => info.Mode == mode).Select(info => (int)info.Length).Distinct(), Is.EqualTo(new[] { 1 + OpcodeTable.OperandBytes(mode) }));
  }

  [Test]
  public void EveryMnemonic_HasAnOpcode()
    => Assert.That(OpcodeTable.Documented.Select(info => info.Mnemonic).Distinct().Order(), Is.EqualTo(Enum.GetValues<Mnemonic>().Where(mnemonic => mnemonic <= Mnemonic.TYA)));

  [Test]
  public void Find_IsTheInverseOfLookup() {
    foreach (var info in OpcodeTable.Documented)
      Assert.That(OpcodeTable.Find(info.Mnemonic, info.Mode), Is.EqualTo(info.Opcode));
    Assert.That(OpcodeTable.Find(Mnemonic.STX, AddressingMode.AbsoluteX), Is.Null);
    Assert.That(OpcodeTable.Find(Mnemonic.STA, AddressingMode.Immediate), Is.Null);
  }

  /// <summary>The manual's values of a few rows that are easy to get wrong.</summary>
  [TestCase(0xCE, Mnemonic.DEC, AddressingMode.Absolute, 6, "NZ")]
  [TestCase(0x6C, Mnemonic.JMP, AddressingMode.Indirect, 5, "")]
  [TestCase(0x91, Mnemonic.STA, AddressingMode.IndirectIndexedY, 6, "")]
  [TestCase(0x28, Mnemonic.PLP, AddressingMode.Implied, 4, "NVDIZC")]
  [TestCase(0x24, Mnemonic.BIT, AddressingMode.ZeroPage, 3, "NVZ")]
  [TestCase(0x00, Mnemonic.BRK, AddressingMode.Implied, 7, "I")]
  public void Row(int opcode, Mnemonic mnemonic, AddressingMode mode, int cycles, string flags)
    => Assert.That(OpcodeTable.Lookup((byte)opcode), Is.EqualTo(new OpcodeInfo((byte)opcode, mnemonic, mode, (byte)(1 + OpcodeTable.OperandBytes(mode)), (byte)cycles, flags)));

  /// <summary>Test design 13: the 151 pairs of PB-Compiler's matrix, captured in <c>pb-compiler-matrix.txt</c>.</summary>
  [Test]
  public void TheTable_AgreesWithPbCompilersMatrix() {
    var pairs = File.ReadAllLines(Path.Combine(ProfileTests.Fixtures, "pb-compiler-matrix.txt"))
      .Where(line => !line.StartsWith('#'))
      .Select(line => line.Split(' '))
      .Select(parts => (Opcode: Convert.ToByte(parts[0][2..], 16), Mnemonic: Enum.Parse<Mnemonic>(parts[1]), Mode: Enum.Parse<AddressingMode>(parts[2])))
      .ToList();
    Assert.That(pairs, Has.Count.EqualTo(151));
    Assert.That(OpcodeTable.Documented.Select(info => (info.Opcode, info.Mnemonic, info.Mode)), Is.EqualTo(pairs.OrderBy(pair => pair.Opcode)));
  }

}
