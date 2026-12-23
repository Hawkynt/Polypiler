using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Tooling.Fuzz;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>
/// <see cref="Mos6502Decoder"/> and <see cref="DisassemblyFormatter"/> (#1018), one test per row of the issue's
/// test design; the comparison with the independent <c>ca65</c>/<c>da65</c> is <c>Mos6502DisassemblerOracleTests</c>.
/// </summary>
[TestFixture]
public sealed class DecoderTests {

  /// <summary>Bytes at consecutive addresses from a start; every other address has none.</summary>
  internal sealed class Bytes(ushort start, params byte[] content) : IMachineCodeSource {

    /// <inheritdoc/>
    public byte? ByteAt(ulong address) => address >= start && address - start < (ulong)content.Length ? content[address - start] : null;

  }

  private static readonly Mos6502Decoder _decoder = new();

  private static readonly byte[] _sum8 = File.ReadAllBytes(Path.Combine(ProfileTests.Fixtures, "sum8.bin"));

  private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal));

  private static Mos6502Instruction Decoded(ushort address, string bytes) {
    var sink = new DiagnosticBag();
    var instruction = _decoder.Decode(new Bytes(address, Hex(bytes)), address, sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    return instruction!.Value;
  }

  private static Diagnostic Refused(IMachineCodeSource source, ushort address) {
    var sink = new DiagnosticBag();
    Assert.That(_decoder.Decode(source, address, sink), Is.Null);
    return sink.Items.Single();
  }

  /// <summary>Test design 1: one opcode per mode.</summary>
  [TestCase("A9 01", Mnemonic.LDA, AddressingMode.Immediate, 0x0001, 2)]
  [TestCase("71 FB", Mnemonic.ADC, AddressingMode.IndirectIndexedY, 0x00FB, 2)]
  [TestCase("6C FF 10", Mnemonic.JMP, AddressingMode.Indirect, 0x10FF, 3)]
  [TestCase("96 10", Mnemonic.STX, AddressingMode.ZeroPageY, 0x0010, 2)]
  [TestCase("0A", Mnemonic.ASL, AddressingMode.Accumulator, 0x0000, 1)]
  [TestCase("60", Mnemonic.RTS, AddressingMode.Implied, 0x0000, 1)]
  public void DocumentedOpcode_DecodesToMnemonicModeOperandAndLength(string bytes, Mnemonic mnemonic, AddressingMode mode, int operand, int length) {
    var instruction = Decoded(0xC000, bytes);
    Assert.That((instruction.Mnemonic, instruction.Mode, (int)instruction.Operand, (int)instruction.Length, instruction.BranchTarget), Is.EqualTo((mnemonic, mode, operand, length, (ushort?)null)));
    Assert.That((instruction.Address, instruction.Opcode), Is.EqualTo(((ushort)0xC000, Hex(bytes)[0])));
  }

  /// <summary>Test design 2: the checksum routine.</summary>
  [Test]
  public void Sum8_SweepsIntoNineInstructions() {
    var sink = new DiagnosticBag();
    var source = new Bytes(0xC000, _sum8);
    var instructions = _decoder.Sweep(source, 0xC000, 0xC00D, sink);
    Assert.That(sink.Items, Is.Empty);
    Assert.That(instructions.Select(instruction => (int)instruction.Length), Is.EqualTo(new[] { 2, 1, 1, 2, 1, 2, 2, 2, 1 }));
    Assert.That(instructions.Select(instruction => DisassemblyFormatter.Format(instruction, source)), Is.EqualTo(new[] {
      "C000  A9 00     LDA #$00",
      "C002  A8        TAY",
      "C003  18        CLC",
      "C004  71 FB     ADC ($FB),Y",
      "C006  C8        INY",
      "C007  C4 FD     CPY $FD",
      "C009  D0 F8     BNE $C003",
      "C00B  85 FE     STA $FE",
      "C00D  60        RTS"
    }));
  }

  /// <summary>Test design 3, in-process: every documented opcode of the table decodes back to its row.</summary>
  [Test]
  public void EveryDocumentedOpcode_DecodesToItsRow() {
    foreach (var info in OpcodeTable.Documented) {
      var instruction = Decoded(0x1000, $"{info.Opcode:X2} 12 34"[..(3 * info.Length - 1)]);
      var operand = info.Length switch { 1 => 0, 2 => 0x12, _ => 0x3412 };
      Assert.That((instruction.Mnemonic, instruction.Mode, (int)instruction.Operand, instruction.Length), Is.EqualTo((info.Mnemonic, info.Mode, operand, info.Length)), $"{info.Opcode:X2}");
    }
  }

  /// <summary>Test design 4 and the upper boundary of test design 7: every undocumented byte value is <c>PLY3410</c>.</summary>
  [Test]
  public void EveryUndocumentedOpcode_IsPLY3410() {
    var undocumented = Enumerable.Range(0, 256).Where(value => OpcodeTable.Lookup((byte)value) is null).ToList();
    Assert.That(undocumented, Has.Count.EqualTo(105).And.Contains(0xFF).And.Contains(0x02));
    foreach (var value in undocumented) {
      var diagnostic = Refused(new Bytes(0x8000, (byte)value, 0x60, 0x60), 0x8000);
      Assert.That((diagnostic.Code, diagnostic.Message, diagnostic.ExitCode), Is.EqualTo(("PLY3410", $"$8000: opcode ${value:X2} is not a documented NMOS 6502 instruction", (ExitCode?)ExitCode.UnsupportedConstruct)));
    }
  }

  /// <summary>Test design 5 and 8: forward and backward branches and the ends of the offset range.</summary>
  [TestCase(0xC000, "F0 05", 0xC007)]
  [TestCase(0xC009, "D0 F8", 0xC003)]
  [TestCase(0xC000, "10 80", 0xBF82)]
  [TestCase(0xC000, "10 7F", 0xC081)]
  [TestCase(0xFFF0, "D0 7F", 0x0071)]
  [TestCase(0x0000, "D0 80", 0xFF82)]
  public void Branch_ResolvesItsTargetModulo65536(int address, string bytes, int target) {
    var instruction = Decoded((ushort)address, bytes);
    Assert.That((instruction.Mode, instruction.BranchTarget), Is.EqualTo((AddressingMode.Relative, (ushort?)target)));
    Assert.That(DisassemblyFormatter.Operation(instruction), Does.EndWith($" ${target:X4}"));
  }

  /// <summary>Test design 6: the flow kinds through the port member.</summary>
  [TestCase("4C 00 C1", FlowKind.Jump, new ulong[] { 0xC100 }, false, "JMP $C100")]
  [TestCase("D0 FE", FlowKind.ConditionalJump, new ulong[] { 0xC000 }, true, "BNE $C000")]
  [TestCase("20 D2 FF", FlowKind.Call, new ulong[] { 0xFFD2 }, true, "JSR $FFD2")]
  [TestCase("60", FlowKind.Return, new ulong[0], false, "RTS")]
  [TestCase("40", FlowKind.Return, new ulong[0], false, "RTI")]
  [TestCase("6C FC FF", FlowKind.IndirectJump, new ulong[0], false, "JMP ($FFFC)")]
  [TestCase("00", FlowKind.Trap, new ulong[0], false, "BRK")]
  [TestCase("A9 01", FlowKind.Sequential, new ulong[0], true, "LDA #$01")]
  public void Disassemble_MapsTheFlow(string bytes, FlowKind flow, ulong[] targets, bool returns, string text) {
    var sink = new DiagnosticBag();
    var result = _decoder.Disassemble(new Bytes(0xC000, Hex(bytes)), 0xC000, Mos6502Decoder.Nmos, sink)!;
    Assert.That(sink.Items, Is.Empty);
    Assert.That((result.Address, result.Length, result.Flow, result.Targets.ToArray(), result.Returns, result.Text), Is.EqualTo((0xC000UL, Hex(bytes).Length, flow, targets, returns, text)));
    Assert.That(result.Payload, Is.EqualTo(_decoder.Decode(new Bytes(0xC000, Hex(bytes)), 0xC000, sink)));
    Assert.That(_decoder.Isa, Is.EqualTo("mos6502"));
  }

  [Test]
  public void Disassemble_OfAnUndocumentedOpcode_IsNullAfterPLY3410() {
    var sink = new DiagnosticBag();
    Assert.That(_decoder.Disassemble(new Bytes(0xC000, 0x02), 0xC000, Mos6502Decoder.Nmos, sink), Is.Null);
    Assert.That(sink.Items.Single().Code, Is.EqualTo("PLY3410"));
  }

  [TestCase("cmos")]
  [TestCase("NMOS")]
  [TestCase("")]
  public void Disassemble_InAnotherMode_IsPLY3400(string mode) {
    var sink = new DiagnosticBag();
    Assert.That(_decoder.Disassemble(new Bytes(0xC000, 0xEA), 0xC000, mode, sink), Is.Null);
    Assert.That((sink.Items.Single().Code, sink.Items.Single().Message), Is.EqualTo(("PLY3400", $"machine profile 'mos6502': decoding mode '{mode}' is not supported; the decoder knows 'nmos'")));
  }

  [TestCase(0xFFFFUL, true)]
  [TestCase(0x10000UL, false)]
  public void Disassemble_AtTheEndOfTheAddressSpace(ulong address, bool decoded) {
    var sink = new DiagnosticBag();
    var result = _decoder.Disassemble(new Bytes(0xFFFF, 0xEA), address, Mos6502Decoder.Nmos, sink);
    Assert.That((result is not null, sink.Items.Select(item => item.Code)), Is.EqualTo((decoded, decoded ? Array.Empty<string>() : ["PLY3412"])));
  }

  /// <summary>Test design 7: the lowest opcode value.</summary>
  [Test]
  public void ByteZero_IsBrk() {
    var instruction = Decoded(0xC000, "00");
    Assert.That((instruction.Mnemonic, instruction.Mode, instruction.Length), Is.EqualTo((Mnemonic.BRK, AddressingMode.Implied, (byte)1)));
  }

  /// <summary>Test design 10: two, one and no operand bytes left for a three-byte instruction.</summary>
  [TestCase("AD 00 10", -1)]
  [TestCase("AD 00", 1)]
  [TestCase("AD", 0)]
  public void ThreeByteInstruction_AtTheEndOfTheSegment(string bytes, int available) {
    var source = new Bytes(0xC0FE, Hex(bytes));
    if (available < 0) {
      Assert.That(Decoded(0xC0FE, bytes).Operand, Is.EqualTo((ushort)0x1000));
      return;
    }

    var diagnostic = Refused(source, 0xC0FE);
    Assert.That((diagnostic.Code, diagnostic.Message, diagnostic.ExitCode), Is.EqualTo(("PLY3411", $"$C0FE: LDA needs 2 operand byte(s), {available} available", (ExitCode?)ExitCode.InvalidSource)));
  }

  [Test]
  public void OperandBytes_WrapToAddressZero() {
    var instruction = _decoder.Decode(new Wrapped(), 0xFFFF, new DiagnosticBag())!.Value;
    Assert.That((instruction.Mnemonic, instruction.Operand), Is.EqualTo((Mnemonic.LDA, (ushort)0x1234)));
  }

  private sealed class Wrapped : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address switch { 0xFFFF => 0xAD, 0x0000 => 0x34, 0x0001 => 0x12, _ => null };

  }

  /// <summary>Test design 11: a sweep of one byte, one that ends inside an instruction, and an empty one.</summary>
  [Test]
  public void Sweep_Boundaries() {
    var sink = new DiagnosticBag();
    Assert.That(_decoder.Sweep(new Bytes(0xC000, 0x60), 0xC000, 0xC000, sink).Single().Mnemonic, Is.EqualTo(Mnemonic.RTS));
    Assert.That(_decoder.Sweep(new Bytes(0xC000, _sum8), 0xC000, 0xC000, sink).Single().Mnemonic, Is.EqualTo(Mnemonic.LDA));
    Assert.That(_decoder.Sweep(new Bytes(0xC000, 0x60), 0xC001, 0xC000, sink), Is.Empty);
    Assert.That(_decoder.Sweep(new Bytes(0xFFFF, 0xEA), 0xFFFF, 0xFFFF, sink).Single().Mnemonic, Is.EqualTo(Mnemonic.NOP));
    Assert.That(sink.Items, Is.Empty);
  }

  [Test]
  public void Sweep_StopsAtADiagnosedOpcode() {
    var sink = new DiagnosticBag();
    var instructions = _decoder.Sweep(new Bytes(0xC000, 0xEA, 0x02, 0xEA), 0xC000, 0xC002, sink);
    Assert.That((instructions.Count, sink.Items.Single().Message), Is.EqualTo((1, "$C001: opcode $02 is not a documented NMOS 6502 instruction")));
  }

  /// <summary>Test design 12: no byte at the address.</summary>
  [Test]
  public void AddressWithoutAByte_IsPLY3412() {
    var diagnostic = Refused(new Bytes(0xC000, _sum8), 0xC00E);
    Assert.That((diagnostic.Code, diagnostic.Message, diagnostic.ExitCode), Is.EqualTo(("PLY3412", "$C00E: no byte to decode", (ExitCode?)ExitCode.InvalidSource)));
  }

  /// <summary>Test design 14: 10 000 random three-byte inputs never throw and give an instruction or a decoder diagnostic.</summary>
  [Test]
  public void RandomInputs_GiveAnInstructionOrADiagnostic() {
    var random = new Random(3410);
    var codes = new HashSet<string>();
    for (var round = 0; round < 10_000; ++round) {
      var bytes = new byte[random.Next(1, 4)];
      random.NextBytes(bytes);
      var sink = new DiagnosticBag();
      var instruction = _decoder.Decode(new Bytes(0xFFFE, bytes), 0xFFFE, sink);
      Assert.That(instruction is null, Is.EqualTo(sink.Items.Count == 1), Convert.ToHexString(bytes));
      codes.UnionWith(sink.Items.Select(item => item.Code));
    }

    Assert.That(codes, Is.EquivalentTo(new[] { "PLY3410", "PLY3411" }));
  }

  [Test]
  public void NullArguments_AreRefused() {
    var source = new Bytes(0, 0xEA);
    var sink = new DiagnosticBag();
    Assert.That(() => _decoder.Decode(null!, 0, sink), Throws.ArgumentNullException);
    Assert.That(() => _decoder.Decode(source, 0, null!), Throws.ArgumentNullException);
    Assert.That(() => _decoder.Sweep(null!, 0, 0, sink), Throws.ArgumentNullException);
    Assert.That(() => _decoder.Sweep(source, 0, 0, null!), Throws.ArgumentNullException);
    Assert.That(() => _decoder.Disassemble(null!, 0, "nmos", sink), Throws.ArgumentNullException);
    Assert.That(() => _decoder.Disassemble(source, 0, null!, sink), Throws.ArgumentNullException);
    Assert.That(() => _decoder.Disassemble(source, 0, "nmos", null!), Throws.ArgumentNullException);
    Assert.That(() => DisassemblyFormatter.Format(default, null!), Throws.ArgumentNullException);
  }

  /// <summary>The operand syntax of every mode.</summary>
  [TestCase("A9 01", "#$01")]
  [TestCase("A5 FB", "$FB")]
  [TestCase("B5 FB", "$FB,X")]
  [TestCase("B6 FB", "$FB,Y")]
  [TestCase("AD 00 C0", "$C000")]
  [TestCase("BD 00 C0", "$C000,X")]
  [TestCase("B9 00 C0", "$C000,Y")]
  [TestCase("6C FC FF", "($FFFC)")]
  [TestCase("A1 FB", "($FB,X)")]
  [TestCase("B1 FB", "($FB),Y")]
  [TestCase("4A", "A")]
  public void Operation_WritesTheOperandSyntax(string bytes, string operand)
    => Assert.That(DisassemblyFormatter.Operation(Decoded(0xC000, bytes)), Does.EndWith(" " + operand));

  [Test]
  public void Format_PadsTheBytesToEightColumns() {
    var source = new Bytes(0x0800, 0x6C, 0xFF, 0x10, 0xEA);
    var sink = new DiagnosticBag();
    Assert.That(_decoder.Sweep(source, 0x0800, 0x0803, sink).Select(instruction => DisassemblyFormatter.Format(instruction, source)),
      Is.EqualTo(new[] { "0800  6C FF 10  JMP ($10FF)", "0803  EA        NOP" }));
  }

  /// <summary>The fuzz target <c>mos6502-decode</c> on its seeds and on random mutations of them.</summary>
  [Test]
  public void TheFuzzTarget_TakesAnyBytes() {
    var target = new Mos6502DecodeFuzzTarget();
    var random = new Random(1018);
    List<byte[]> inputs = [[], _sum8, [0x02, 0x60], [0xAD, 0x00], new byte[0x4001]];
    for (var round = 0; round < 1_000; ++round) {
      var bytes = new byte[random.Next(1, 24)];
      random.NextBytes(bytes);
      inputs.Add(bytes);
    }

    foreach (var input in inputs)
      Assert.DoesNotThrow(() => target.Execute(input), Convert.ToHexString(input));
    Assert.That(target.Id, Is.EqualTo("mos6502-decode"));
  }

  [Test]
  public void TheFuzzCheck_FailsAResultThatBreaksTheContract() {
    var rts = Decoded(0xC000, "60");
    var undocumented = Diagnostic.Create(Core.MachineSemantics.Profiles.Mos6502Diagnostics.UndocumentedOpcode, null, (ushort)0xC001, (byte)0x02);
    var noByte = Diagnostic.Create(Core.MachineSemantics.Profiles.Mos6502Diagnostics.NoByte, null, (ushort)0xC001);
    Assert.DoesNotThrow(() => Mos6502DecodeFuzzTarget.Check([rts], [undocumented], 0xC000));
    Assert.Throws<InvalidOperationException>(() => Mos6502DecodeFuzzTarget.Check([rts], [undocumented, undocumented], 0xC000));
    Assert.Throws<InvalidOperationException>(() => Mos6502DecodeFuzzTarget.Check([rts], [noByte], 0xC000));
    Assert.Throws<InvalidOperationException>(() => Mos6502DecodeFuzzTarget.Check([Decoded(0xC000, "AD 00 10")], [], 0xC001));
    Assert.Throws<ArgumentNullException>(() => Mos6502DecodeFuzzTarget.Check(null!, [], 0));
    Assert.Throws<ArgumentNullException>(() => Mos6502DecodeFuzzTarget.Check([], null!, 0));
  }

}
