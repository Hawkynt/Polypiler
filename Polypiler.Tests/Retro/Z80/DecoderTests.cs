using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Z80;
using Polypiler.Tooling.Fuzz;

namespace Polypiler.Tests.Retro.Z80;

/// <summary>
/// <see cref="Z80Decoder"/>, <see cref="Z80Formatter"/> and <see cref="Z80OpcodeTable"/> (#1052), one group per row of
/// the issue's test design; the comparison with the independent <c>z88dk-z80asm</c> and <c>z88dk-dis</c> is
/// <c>Z80DisassemblerOracleTests</c>.
/// </summary>
[TestFixture]
public sealed class DecoderTests {

  /// <summary>Bytes by address; every other address has none.</summary>
  private sealed class Bytes(IReadOnlyDictionary<ulong, byte> content) : IMachineCodeSource {

    public Bytes(ushort start, params byte[] content) : this(content.Select((value, index) => (Address: (ulong)(ushort)(start + index), value)).ToDictionary(pair => pair.Address, pair => pair.value)) { }

    public byte? ByteAt(ulong address) => content.TryGetValue(address, out var value) ? value : null;

  }

  private static readonly Z80Decoder _decoder = new();

  private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal));

  private static Z80Instruction Decoded(ushort address, string bytes) {
    var sink = new DiagnosticBag();
    var instruction = _decoder.Decode(new Bytes(address, Hex(bytes)), address, sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    return instruction!.Value;
  }

  private static Diagnostic Refused(ushort address, string bytes) {
    var sink = new DiagnosticBag();
    Assert.That(_decoder.Decode(new Bytes(address, Hex(bytes)), address, sink), Is.Null);
    return sink.Items.Single();
  }

  // ---- test design 1: one instruction per table ----

  /// <summary>The outline rows of the feature: one encoding of each table.</summary>
  [TestCase("3E 7F", "LD A,$7F", 2)]
  [TestCase("C6 01", "ADD A,$01", 2)]
  [TestCase("CB 47", "BIT 0,A", 2)]
  [TestCase("ED B0", "LDIR", 2)]
  [TestCase("DD 7E 05", "LD A,(IX+$05)", 3)]
  [TestCase("FD 36 FD 2A", "LD (IY-$03),$2A", 4)]
  [TestCase("DD CB 05 46", "BIT 0,(IX+$05)", 4)]
  [TestCase("10 FE", "DJNZ $8000", 2)]
  [TestCase("FD CB FB FE", "SET 7,(IY-$05)", 4)]
  [TestCase("ED 4B 34 12", "LD BC,($1234)", 4)]
  [TestCase("DD 21 34 12", "LD IX,$1234", 4)]
  [TestCase("DD E9", "JP (IX)", 2)]
  [TestCase("FD E3", "EX (SP),IY", 2)]
  public void OneEncodingOfEachTable(string bytes, string text, int length) {
    var instruction = Decoded(0x8000, bytes);
    Assert.That((Z80Formatter.Format(instruction), instruction.Length, instruction.Address), Is.EqualTo((text, length, (ushort)0x8000)));
    Assert.That(instruction.Bytes.ToArray(), Is.EqualTo(Hex(bytes)));
  }

  /// <summary>The operands are typed as the issue names them.</summary>
  [Test]
  public void TheOperandsAreTyped() {
    Assert.That(Decoded(0x8000, "FD 36 FD 2A"), Is.EqualTo(new Z80Instruction(0x8000, Hex("FD 36 FD 2A"), Z80Mnemonic.LD, new Z80Operand.MemIndexed(Z80IndexRegister.IY, -3), new Z80Operand.Imm8(0x2A), null)));
    Assert.That(Decoded(0x8000, "10 FE"), Is.EqualTo(new Z80Instruction(0x8000, Hex("10 FE"), Z80Mnemonic.DJNZ, new Z80Operand.Imm16(0x8000), null, 0x8000)));
    Assert.That((Decoded(0, "C2 34 12").Op1, Decoded(0, "D8").Op1, Decoded(0, "38 00").Op1), Is.EqualTo((new Z80Operand.Condition("NZ"), new Z80Operand.Condition("C"), new Z80Operand.Condition("C"))));
    Assert.That((Decoded(0, "79").Op2, Decoded(0, "ED 78").Op2, Decoded(0, "DB FE").Op2), Is.EqualTo((new Z80Operand.Reg8("C"), new Z80Operand.PortC(), new Z80Operand.Port8(0xFE))));
    Assert.That((Decoded(0, "08").Op2, Decoded(0, "0A").Op2, Decoded(0, "32 34 12").Op1), Is.EqualTo((new Z80Operand.Reg16("AF'"), new Z80Operand.MemReg16("BC"), new Z80Operand.MemAbs(0x1234))));
    Assert.That((Decoded(0, "FF").Op1, Decoded(0, "ED 5E").Op1, Decoded(0, "CB 7E").Op1), Is.EqualTo((new Z80Operand.RstVector(0x38), new Z80Operand.InterruptMode(2), new Z80Operand.BitIndex(7))));
    Assert.That((Decoded(0, "ED 57").Op2, Decoded(0, "ED 4F").Op1), Is.EqualTo((new Z80Operand.Reg8("I"), new Z80Operand.Reg8("R"))));
  }

  // ---- test design 2: every documented encoding ----

  /// <summary>
  /// Every documented row decodes to its own mnemonic, operands and length, with <c>n = $12</c>, <c>nn = $3456</c>,
  /// <c>d = $05</c> and <c>e = $12</c>; the same bytes are <c>all-documented.bin</c> of the oracle test.
  /// </summary>
  [Test]
  public void EveryDocumentedRowDecodesToItself() {
    var rows = Z80OpcodeTable.Documented;
    Assert.That(rows, Has.Length.EqualTo(698));
    foreach (var row in rows) {
      var opcode = row.Opcode.ToArray();
      var bytes = opcode is [_, 0xCB, var last] ? [opcode[0], 0xCB, 0x05, last] : opcode.Concat(row.Mode switch {
        "immediate" or "relative" => new byte[] { 0x12 },
        "immediateExtended" => [0x56, 0x34],
        "indexed" => [0x05],
        "indexedImmediate" => [0x05, 0x12],
        _ => []
      }).ToArray();
      var text = row.Mnemonic + (row.Operands.Length == 0 ? "" : " " + string.Join(',', row.Operands.Split(',').Select(operand => operand switch {
        "n" => "$12",
        "nn" => "$3456",
        "(nn)" => "($3456)",
        "(n)" => "($12)",
        "e" => "$8014",
        _ => operand.Replace("+d", "+$05", StringComparison.Ordinal)
      })));
      var instruction = Decoded(0x8000, Convert.ToHexString(bytes));
      Assert.That((Z80Formatter.Format(instruction), instruction.Length), Is.EqualTo((text, row.Length)), Convert.ToHexString(bytes));
    }
  }

  /// <summary>The table has the rows the issue counts, per table.</summary>
  [Test]
  public void TheTableHasTheRowsOfEachTable() {
    static (int Documented, int Undocumented) Count(Func<ImmutableArray<byte>, bool> table)
      => (Z80OpcodeTable.Rows.Count(row => row.Documented && table(row.Opcode)), Z80OpcodeTable.Rows.Count(row => !row.Documented && table(row.Opcode)));

    Assert.That(Count(opcode => opcode.Length == 1), Is.EqualTo((252, 0)));
    Assert.That(Count(opcode => opcode[0] == 0xCB), Is.EqualTo((248, 8)));
    Assert.That(Count(opcode => opcode[0] == 0xED), Is.EqualTo((58, 0)));
    Assert.That(Count(opcode => opcode is [0xDD, not 0xCB]), Is.EqualTo((39, 46)));
    Assert.That(Count(opcode => opcode is [0xFD, not 0xCB]), Is.EqualTo((39, 46)));
    Assert.That(Count(opcode => opcode is [0xDD, 0xCB, _]), Is.EqualTo((31, 1)));
    Assert.That(Count(opcode => opcode is [0xFD, 0xCB, _]), Is.EqualTo((31, 1)));
    Assert.That(Z80OpcodeTable.Rows.Where(row => !row.Documented).SelectMany(row => row.Flags), Is.Empty);
    Assert.That(Z80OpcodeTable.Lookup(0xCB, 0x30), Is.EqualTo(Z80OpcodeTable.Rows.Single(row => row.Opcode.SequenceEqual(new byte[] { 0xCB, 0x30 }))));
    Assert.That(Z80OpcodeTable.Lookup(0x3E)!.Flags, Is.Empty);
    Assert.That(Z80OpcodeTable.Lookup(0x80)!.Flags, Is.EqualTo(new[] { "S", "Z", "H", "PV", "N", "C" }));
    Assert.That((Z80OpcodeTable.Lookup(0xED, 0x00), Z80OpcodeTable.Lookup(0xDD, 0x00)), Is.EqualTo(((Z80OpcodeInfo?)null, (Z80OpcodeInfo?)null)));
  }

  // ---- test design 3: undocumented encodings ----

  /// <summary>Each class of undocumented encoding is refused with its bytes.</summary>
  [TestCase("CB 30", "CB 30")]
  [TestCase("CB 37", "CB 37")]
  [TestCase("DD 44", "DD 44")]
  [TestCase("FD 2E 01", "FD 2E")]
  [TestCase("DD 7C", "DD 7C")]
  [TestCase("ED 54", "ED 54")]
  [TestCase("ED 70", "ED 70")]
  [TestCase("ED 71", "ED 71")]
  [TestCase("ED 00", "ED 00")]
  [TestCase("ED FF", "ED FF")]
  [TestCase("DD CB 05 40", "DD CB 05 40")]
  [TestCase("FD CB 05 07", "FD CB 05 07")]
  [TestCase("DD CB 05 36", "DD CB 05 36")]
  public void AnUndocumentedEncodingIsRefused(string bytes, string named) {
    var problem = Refused(0x8000, bytes);
    Assert.That((problem.Code, problem.Message), Is.EqualTo(("PLY3501", $"$8000: {named} is an undocumented Z80 encoding")));
  }

  // ---- test design 4: prefix misuse ----

  /// <summary>A DD or FD prefix before a byte it does not change, or before another prefix, is refused.</summary>
  [TestCase("DD 00", "$DD", "$00")]
  [TestCase("DD FD 21 00 00", "$DD", "$FD")]
  [TestCase("FD DD", "$FD", "$DD")]
  [TestCase("DD DD", "$DD", "$DD")]
  [TestCase("DD ED B0", "$DD", "$ED")]
  [TestCase("DD EB", "$DD", "$EB")]
  [TestCase("FD 76", "$FD", "$76")]
  [TestCase("DD C3 00 00", "$DD", "$C3")]
  public void APrefixWithoutEffectIsRefused(string bytes, string prefix, string next) {
    var problem = Refused(0x8000, bytes);
    Assert.That((problem.Code, problem.Message), Is.EqualTo(("PLY3503", $"$8000: prefix {prefix} has no documented effect on {next}")));
  }

  // ---- test design 5 and 6: displacement and offset boundaries ----

  /// <summary>The displacement is signed: -128 and +127 at its ends, and zero as <c>+$00</c>.</summary>
  [TestCase("DD 7E 80", "LD A,(IX-$80)")]
  [TestCase("DD 7E 7F", "LD A,(IX+$7F)")]
  [TestCase("DD 7E FF", "LD A,(IX-$01)")]
  [TestCase("DD 7E 00", "LD A,(IX+$00)")]
  [TestCase("FD CB 80 C6", "SET 0,(IY-$80)")]
  public void TheDisplacementIsSigned(string bytes, string text) => Assert.That(Z80Formatter.Format(Decoded(0x8000, bytes)), Is.EqualTo(text));

  /// <summary>The relative offset is signed and its target wraps modulo 65536.</summary>
  [TestCase(0x8000, "18 80", 0x7F82)]
  [TestCase(0x8000, "18 7F", 0x8081)]
  [TestCase(0xFFF0, "18 7F", 0x0071)]
  [TestCase(0x0010, "18 80", 0xFF92)]
  [TestCase(0x8000, "20 FE", 0x8000)]
  public void TheRelativeTargetWraps(int address, string bytes, int target) {
    var instruction = Decoded((ushort)address, bytes);
    Assert.That((instruction.BranchTarget, instruction.Op2 ?? instruction.Op1), Is.EqualTo(((ushort?)target, (Z80Operand)new Z80Operand.Imm16((ushort)target))));
  }

  /// <summary>An instruction that runs over $FFFF continues at $0000.</summary>
  [Test]
  public void AnInstructionWrapsTheAddressSpace() {
    var source = new Bytes(new Dictionary<ulong, byte> { [0xFFFF] = 0xC3, [0x0000] = 0x34, [0x0001] = 0x12 });
    var sink = new DiagnosticBag();
    var instruction = _decoder.Decode(source, 0xFFFF, sink)!.Value;
    Assert.That((Z80Formatter.Format(instruction), instruction.Length, sink.Items.Count), Is.EqualTo(("JP $1234", 3, 0)));
  }

  // ---- test design 8 and 9: missing bytes ----

  /// <summary>The bytes end inside an instruction: the diagnostic counts the bytes there are.</summary>
  [TestCase("DD CB 05", 3)]
  [TestCase("DD CB", 2)]
  [TestCase("DD", 1)]
  [TestCase("DD 7E", 2)]
  [TestCase("FD 36 05", 3)]
  [TestCase("CB", 1)]
  [TestCase("ED", 1)]
  [TestCase("ED 43 34", 3)]
  [TestCase("C3 34", 2)]
  [TestCase("3E", 1)]
  public void ATruncatedInstructionIsRefused(string bytes, int count) {
    var problem = Refused(0x8000, bytes);
    Assert.That((problem.Code, problem.Message), Is.EqualTo(("PLY3502", $"$8000: instruction is truncated after {count} byte(s)")));
  }

  /// <summary>An address without a byte is the shared loader diagnostic.</summary>
  [Test]
  public void AnAddressWithoutAByteIsRefused() {
    var problem = Refused(0x9000, "");
    Assert.That((problem.Code, problem.Message), Is.EqualTo(("PLY3412", "$9000: no byte to decode")));
  }

  // ---- the disassembler port ----

  private static DisassembledInstruction Disassembled(ushort address, string bytes) {
    var sink = new DiagnosticBag();
    var instruction = _decoder.Disassemble(new Bytes(address, Hex(bytes)), address, Z80Decoder.Nmos, sink);
    Assert.That(sink.Items, Is.Empty);
    return instruction!;
  }

  /// <summary>Each kind of control transfer has its flow, targets and fall-through.</summary>
  [TestCase("C3 34 12", FlowKind.Jump, new ulong[] { 0x1234 }, false)]
  [TestCase("CA 34 12", FlowKind.ConditionalJump, new ulong[] { 0x1234 }, true)]
  [TestCase("E9", FlowKind.IndirectJump, new ulong[0], false)]
  [TestCase("DD E9", FlowKind.IndirectJump, new ulong[0], false)]
  [TestCase("18 FE", FlowKind.Jump, new ulong[] { 0x8000 }, false)]
  [TestCase("30 02", FlowKind.ConditionalJump, new ulong[] { 0x8004 }, true)]
  [TestCase("10 FE", FlowKind.ConditionalJump, new ulong[] { 0x8000 }, true)]
  [TestCase("CD 34 12", FlowKind.Call, new ulong[] { 0x1234 }, true)]
  [TestCase("FC 34 12", FlowKind.Call, new ulong[] { 0x1234 }, true)]
  [TestCase("CF", FlowKind.Call, new ulong[] { 0x08 }, true)]
  [TestCase("C9", FlowKind.Return, new ulong[0], false)]
  [TestCase("C8", FlowKind.Return, new ulong[0], true)]
  [TestCase("ED 4D", FlowKind.Return, new ulong[0], false)]
  [TestCase("ED 45", FlowKind.Return, new ulong[0], false)]
  [TestCase("76", FlowKind.Trap, new ulong[0], true)]
  [TestCase("00", FlowKind.Sequential, new ulong[0], true)]
  [TestCase("ED B0", FlowKind.Sequential, new ulong[0], true)]
  public void EachTransferHasItsFlow(string bytes, FlowKind flow, ulong[] targets, bool returns) {
    var instruction = Disassembled(0x8000, bytes);
    Assert.That((instruction.Flow, instruction.Targets.ToArray(), instruction.Returns), Is.EqualTo((flow, targets, returns)));
    Assert.That((instruction.Address, instruction.Length, instruction.Text), Is.EqualTo((0x8000UL, Hex(bytes).Length, Z80Formatter.Format((Z80Instruction)instruction.Payload))));
  }

  /// <summary>The port refuses another mode, an address beyond 16 bits and bytes the decoder refuses.</summary>
  [Test]
  public void ThePortRefusesWhatTheDecoderCannotGive() {
    var source = new Bytes(0x8000, 0xCB, 0x30);
    Assert.That(_decoder.Isa, Is.EqualTo("z80"));

    var mode = new DiagnosticBag();
    Assert.That(_decoder.Disassemble(source, 0x8000, "z180", mode), Is.Null);
    Assert.That(mode.Items.Single().Message, Is.EqualTo("machine profile 'z80': decoding mode 'z180' is not supported; the decoder knows 'nmos'"));

    var wide = new DiagnosticBag();
    Assert.That(_decoder.Disassemble(source, 0x10000, Z80Decoder.Nmos, wide), Is.Null);
    Assert.That(wide.Items.Single().Code, Is.EqualTo("PLY3412"));

    var undocumented = new DiagnosticBag();
    Assert.That(_decoder.Disassemble(source, 0x8000, Z80Decoder.Nmos, undocumented), Is.Null);
    Assert.That(undocumented.Items.Single().Code, Is.EqualTo("PLY3501"));

    Assert.Throws<ArgumentNullException>(() => _decoder.Disassemble(null!, 0, Z80Decoder.Nmos, mode));
    Assert.Throws<ArgumentNullException>(() => _decoder.Disassemble(source, 0, null!, mode));
    Assert.Throws<ArgumentNullException>(() => _decoder.Disassemble(source, 0, Z80Decoder.Nmos, null!));
    Assert.Throws<ArgumentNullException>(() => _decoder.Decode(null!, 0, mode));
    Assert.Throws<ArgumentNullException>(() => _decoder.Decode(source, 0, null!));
  }

  // ---- sweeping ----

  /// <summary>A sweep decodes one instruction after another and stops at a diagnostic, its end or the end of the address space.</summary>
  [Test]
  public void ASweepDecodesUntilItsEndOrADiagnostic() {
    var source = new Bytes(0x8000, Hex("3E 7F DD 7E 05 C9 CB 30"));
    var sink = new DiagnosticBag();
    Assert.That(_decoder.Sweep(source, 0x8000, 0x8007, sink).Select(Z80Formatter.Format), Is.EqualTo(new[] { "LD A,$7F", "LD A,(IX+$05)", "RET" }));
    Assert.That(sink.Items.Single().Code, Is.EqualTo("PLY3501"));

    Assert.That(_decoder.Sweep(source, 0x8000, 0x8004, new DiagnosticBag()), Has.Count.EqualTo(2));
    Assert.That(_decoder.Sweep(source, 0x8001, 0x8000, new DiagnosticBag()), Is.Empty);
    Assert.That(_decoder.Sweep(new Bytes(0xFFFF, 0x00), 0xFFFF, 0xFFFF, new DiagnosticBag()), Has.Count.EqualTo(1));
    Assert.Throws<ArgumentNullException>(() => _decoder.Sweep(null!, 0, 0, sink));
    Assert.Throws<ArgumentNullException>(() => _decoder.Sweep(source, 0, 0, null!));
  }

  // ---- the instruction and the formatter ----

  /// <summary>Instructions are equal by their fields and their bytes, not by the buffer that holds them.</summary>
  [Test]
  public void InstructionsAreEqualByTheirBytes() {
    var first = Decoded(0x8000, "DD 36 05 2A");
    var second = Decoded(0x8000, "DD 36 05 2A");
    Assert.That((first.Equals(second), first.GetHashCode() == second.GetHashCode()), Is.EqualTo((true, true)));
    Assert.That(first, Is.Not.EqualTo(Decoded(0x8000, "DD 36 05 2B")));
    Assert.That(first, Is.Not.EqualTo(Decoded(0x8000, "FD 36 05 2A")));
    Assert.That(first, Is.Not.EqualTo(first with { Address = 0x8001 }));
    Assert.That(first, Is.Not.EqualTo(first with { Mnemonic = Z80Mnemonic.ADD }));
    Assert.That(first, Is.Not.EqualTo(first with { Op1 = null }));
    Assert.That(first, Is.Not.EqualTo(first with { Op2 = null }));
    Assert.That(first, Is.Not.EqualTo(first with { BranchTarget = 1 }));
  }

  /// <summary>Every operand has its Zilog spelling.</summary>
  [Test]
  public void EveryOperandHasItsSpelling() {
    Z80Operand[] operands = [new Z80Operand.Reg8("A"), new Z80Operand.Reg16("AF'"), new Z80Operand.Imm8(0x0F), new Z80Operand.Imm16(0x00FF), new Z80Operand.MemReg16("SP"),
      new Z80Operand.MemIndexed(Z80IndexRegister.IY, 0), new Z80Operand.MemAbs(0xBEEF), new Z80Operand.Port8(0xFE), new Z80Operand.PortC(), new Z80Operand.Condition("PO"),
      new Z80Operand.BitIndex(3), new Z80Operand.RstVector(0x18), new Z80Operand.InterruptMode(1)];
    Assert.That(operands.Select(Z80Formatter.Operand), Is.EqualTo(new[] { "A", "AF'", "$0F", "$00FF", "(SP)", "(IY+$00)", "($BEEF)", "($FE)", "(C)", "PO", "3", "$18", "1" }));
    Assert.Throws<ArgumentNullException>(() => Z80Formatter.Operand(null!));
    Assert.That(Z80Formatter.Format(Decoded(0x8000, "00")), Is.EqualTo("NOP"));
  }

  // ---- test design 10: fuzzing ----

  /// <summary>10 000 random 4-byte inputs give an instruction or one of the three diagnostics, never an exception.</summary>
  [Test]
  public void RandomBytesGiveAnInstructionOrOneDiagnostic() {
    var random = new Random(3501);
    var codes = new HashSet<string>(StringComparer.Ordinal);
    var bytes = new byte[4];
    for (var round = 0; round < 10_000; ++round) {
      random.NextBytes(bytes);
      var sink = new DiagnosticBag();
      var instruction = _decoder.Decode(new Bytes(0x8000, bytes), 0x8000, sink);
      if (instruction is { } decoded)
        Assert.That((sink.Items.Count, decoded.Length), Is.EqualTo((0, decoded.Bytes.Length)));
      else
        codes.Add(sink.Items.Single().Code);
    }

    Assert.That(codes, Is.SubsetOf(new[] { "PLY3501", "PLY3503" }));
  }

  /// <summary>The fuzz target <c>z80-decode</c> on its seeds, large and empty inputs and random bytes.</summary>
  [Test]
  public void TheFuzzTargetTakesAnyBytes() {
    var target = new Z80DecodeFuzzTarget();
    var random = new Random(1052);
    List<byte[]> inputs = [[], Hex("3E 7F DD 7E 05 C9"), Hex("CB 30"), Hex("DD 00"), Hex("DD CB 05"), new byte[0x4001]];
    for (var round = 0; round < 1_000; ++round) {
      var input = new byte[random.Next(1, 24)];
      random.NextBytes(input);
      inputs.Add(input);
    }

    foreach (var input in inputs)
      Assert.DoesNotThrow(() => target.Execute(input), Convert.ToHexString(input));
    Assert.That(target.Id, Is.EqualTo("z80-decode"));
  }

  /// <summary>The fuzz check fails a result that breaks the decoder's contract.</summary>
  [Test]
  public void TheFuzzCheckFailsAResultThatBreaksTheContract() {
    var ret = Decoded(0x8000, "C9");
    var undocumented = Refused(0x8001, "CB 30");
    var noByte = Refused(0x8001, "");
    Assert.DoesNotThrow(() => Z80DecodeFuzzTarget.Check([ret], [undocumented], 0x8000));
    Assert.DoesNotThrow(() => Z80DecodeFuzzTarget.Check([ret], [Refused(0x8001, "DD"), ], 0x8000));
    Assert.DoesNotThrow(() => Z80DecodeFuzzTarget.Check([ret], [Refused(0x8001, "DD 00")], 0x8000));
    Assert.Throws<InvalidOperationException>(() => Z80DecodeFuzzTarget.Check([ret], [undocumented, undocumented], 0x8000));
    Assert.Throws<InvalidOperationException>(() => Z80DecodeFuzzTarget.Check([ret], [noByte], 0x8000));
    Assert.Throws<InvalidOperationException>(() => Z80DecodeFuzzTarget.Check([Decoded(0x8000, "C3 34 12")], [], 0x8001));
    Assert.Throws<ArgumentNullException>(() => Z80DecodeFuzzTarget.Check(null!, [], 0));
    Assert.Throws<ArgumentNullException>(() => Z80DecodeFuzzTarget.Check([], null!, 0));
  }

}
