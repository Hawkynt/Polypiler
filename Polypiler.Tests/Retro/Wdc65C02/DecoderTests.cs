using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.Mos6502;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Retro.Mos6502;

namespace Polypiler.Tests.Retro.Wdc65C02;

/// <summary>
/// <see cref="Cmos65C02Decoder"/> and the three 65C02 tables (#1029), one test per row of the issue's test design.
/// The instruction lengths are checked against the vendored <c>SingleStepTests/65x02</c> sample of each variant;
/// the comparison with the independent <c>ca65</c>/<c>da65</c> is <c>Cmos65C02DisassemblerOracleTests</c>.
/// </summary>
[TestFixture]
public sealed class DecoderTests {

  private sealed class Bytes(ushort start, params byte[] content) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= start && address - start < (ulong)content.Length ? content[address - start] : null;

  }

  private static readonly string _singleStep = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "singlestep");

  private static readonly Cmos65C02Decoder _wdc = new(Cpu65C02Variant.Wdc);
  private static readonly Cmos65C02Decoder _rockwell = new(Cpu65C02Variant.Rockwell);
  private static readonly Cmos65C02Decoder _synertek = new(Cpu65C02Variant.Synertek);

  private static Cmos65C02Decoder Decoder(string cpu) => cpu switch { "wdc65c02" => _wdc, "rockwell65c02" => _rockwell, _ => _synertek };

  private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal));

  private static (Mos6502Instruction? Instruction, List<Diagnostic> Diagnostics) Decode(string cpu, ushort address, string bytes) {
    var sink = new DiagnosticBag();
    var instruction = Decoder(cpu).Decode(new Bytes(address, Hex(bytes)), address, sink);
    return (instruction, [.. sink.Items]);
  }

  private static Mos6502Instruction Decoded(string cpu, ushort address, string bytes) {
    var (instruction, diagnostics) = Decode(cpu, address, bytes);
    Assert.That(diagnostics, Is.Empty, string.Join("; ", diagnostics));
    return instruction!.Value;
  }

  /// <summary>Test design 1: the new instructions and modes.</summary>
  [TestCase("80 FE", "BRA $C000", 2)]
  [TestCase("64 10", "STZ $10", 2)]
  [TestCase("B2 10", "LDA ($10)", 2)]
  [TestCase("7C 00 20", "JMP ($2000,X)", 3)]
  [TestCase("1A", "INC A", 1)]
  [TestCase("3A", "DEC A", 1)]
  [TestCase("89 80", "BIT #$80", 2)]
  [TestCase("34 10", "BIT $10,X", 2)]
  [TestCase("3C 00 20", "BIT $2000,X", 3)]
  [TestCase("DA", "PHX", 1)]
  [TestCase("5A", "PHY", 1)]
  [TestCase("FA", "PLX", 1)]
  [TestCase("7A", "PLY", 1)]
  [TestCase("9E 00 20", "STZ $2000,X", 3)]
  [TestCase("14 10", "TRB $10", 2)]
  [TestCase("0C 00 20", "TSB $2000", 3)]
  [TestCase("37 10", "RMB3 $10", 2)]
  [TestCase("F7 10", "SMB7 $10", 2)]
  [TestCase("0F 10 05", "BBR0 $10,$C008", 3)]
  [TestCase("FF 10 FD", "BBS7 $10,$C000", 3)]
  [TestCase("CB", "WAI", 1)]
  [TestCase("DB", "STP", 1)]
  public void CmosInstruction_DecodesToItsText(string bytes, string text, int length) {
    var instruction = Decoded("wdc65c02", 0xC000, bytes);
    Assert.That((DisassemblyFormatter.Operation(instruction), (int)instruction.Length, instruction.Reserved), Is.EqualTo((text, length, false)));
  }

  [Test]
  public void ABitInstruction_CarriesItsBitAndPageZeroAddress() {
    var instruction = Decoded("rockwell65c02", 0xC000, "5F 7E 05");
    Assert.That((instruction.Mnemonic, instruction.BitIndex, instruction.Mode, instruction.Operand, instruction.BranchTarget), Is.EqualTo((Mnemonic.BBR, (byte?)5, AddressingMode.ZeroPageRelative, (ushort)0x7E, (ushort?)0xC008)));
    Assert.That(Decoded("rockwell65c02", 0xC000, "A7 7E").BitIndex, Is.EqualTo((byte?)2));
    Assert.That(Decoded("rockwell65c02", 0xC000, "A9 7E").BitIndex, Is.Null);
  }

  /// <summary>Test design 2, in-process: every row of each table decodes back to itself, 3 × 256.</summary>
  [TestCase("wdc65c02", 212)]
  [TestCase("rockwell65c02", 210)]
  [TestCase("synertek65c02", 178)]
  public void EveryOpcodeOfTheVariant_DecodesToItsRow(string cpu, int defined) {
    var table = OpcodeTable.For(cpu);
    Assert.That((table.Length, table.Count(info => info is { Reserved: false })), Is.EqualTo((256, defined)));
    for (var opcode = 0; opcode < 256; ++opcode) {
      var info = table[opcode]!;
      var (instruction, diagnostics) = Decode(cpu, 0x1000, $"{opcode:X2} 12 34"[..(3 * info.Length - 1)]);
      Assert.That((instruction!.Value.Mnemonic, instruction.Value.Mode, instruction.Value.Length, instruction.Value.BitIndex, instruction.Value.Reserved), Is.EqualTo((info.Mnemonic, info.Mode, info.Length, info.BitIndex, info.Reserved)), $"{cpu} {opcode:X2}");
      Assert.That(diagnostics.Select(item => item.Code), Is.EqualTo(info.Reserved ? ["PLY3460"] : Array.Empty<string>()), $"{cpu} {opcode:X2}");
    }
  }

  /// <summary>The base set is in every variant, the bit instructions in two, STP and WAI in one.</summary>
  [Test]
  public void TheVariants_NestAsTheDataSheetsSay() {
    var (synertek, rockwell, wdc) = (OpcodeTable.For("synertek65c02"), OpcodeTable.For("rockwell65c02"), OpcodeTable.For("wdc65c02"));
    for (var opcode = 0; opcode < 256; ++opcode) {
      if (synertek[opcode] is { Reserved: false } basic)
        Assert.That((rockwell[opcode], wdc[opcode]), Is.EqualTo((basic, basic)), $"{opcode:X2}");
      if (rockwell[opcode] is { Reserved: false } bit)
        Assert.That(wdc[opcode], Is.EqualTo(bit), $"{opcode:X2}");
      if (OpcodeTable.Lookup((byte)opcode) is { } nmos)
        Assert.That((synertek[opcode]!.Mnemonic, synertek[opcode]!.Mode, synertek[opcode]!.Length), Is.EqualTo((nmos.Mnemonic, nmos.Mode, nmos.Length)), $"{opcode:X2}");
    }

    Assert.That(Enumerable.Range(0, 256).Count(opcode => wdc[opcode]!.BitIndex is not null), Is.EqualTo(32));
    Assert.That(Enumerable.Range(0, 256).Where(opcode => rockwell[opcode]!.Mnemonic is Mnemonic.RMB or Mnemonic.SMB or Mnemonic.BBR or Mnemonic.BBS).Select(opcode => opcode & 0x0F).Distinct().Order(), Is.EqualTo(new[] { 0x07, 0x0F }));
  }

  /// <summary>Test design 3: the bytes whose meaning depends on the variant.</summary>
  [TestCase("07 10", "RMB0 $10", "RMB0 $10", "NOP")]
  [TestCase("CB", "WAI", "NOP", "NOP")]
  [TestCase("DB", "STP", "NOP", "NOP")]
  [TestCase("A7 10", "SMB2 $10", "SMB2 $10", "NOP")]
  public void VariantDependentBytes(string bytes, string wdc, string rockwell, string synertek) {
    var texts = new[] { "wdc65c02", "rockwell65c02", "synertek65c02" }.Select(cpu => Decode(cpu, 0xC000, bytes)).Select(result => DisassemblyFormatter.Operation(result.Instruction!.Value));
    Assert.That(texts, Is.EqualTo(new[] { wdc, rockwell, synertek }));
  }

  /// <summary>Test design 4: the NMOS suite decodes identically on every variant.</summary>
  [TestCase("wdc65c02")]
  [TestCase("rockwell65c02")]
  [TestCase("synertek65c02")]
  public void TheNmosSuite_DecodesAsOnTheNmosPart(string cpu) {
    var bytes = File.ReadAllBytes(Path.Combine(ProfileTests.Fixtures, "all-documented.bin"));
    var source = new Bytes(0xC000, bytes);
    var sink = new DiagnosticBag();
    var nmos = new Mos6502Decoder().Sweep(source, 0xC000, (ushort)(0xC000 + bytes.Length - 1), sink);
    var cmos = Decoder(cpu).Sweep(source, 0xC000, (ushort)(0xC000 + bytes.Length - 1), sink);
    Assert.That(sink.Items, Is.Empty);
    Assert.That(cmos, Has.Count.EqualTo(151));
    Assert.That(cmos, Is.EqualTo(nmos));
  }

  /// <summary>Test design 5: the ends of the offset range of a bit branch, and the wrap of the address space.</summary>
  [TestCase(0xC000, "0F 10 80", 0xBF83)]
  [TestCase(0xC000, "0F 10 7F", 0xC082)]
  [TestCase(0xFFF0, "8F 10 7F", 0x0072)]
  [TestCase(0x0000, "8F 10 80", 0xFF83)]
  public void BitBranch_ResolvesItsTargetModulo65536(int address, string bytes, int target) {
    var instruction = Decoded("wdc65c02", (ushort)address, bytes);
    Assert.That((instruction.Mode, instruction.Operand, instruction.BranchTarget), Is.EqualTo((AddressingMode.ZeroPageRelative, (ushort)0x10, (ushort?)target)));
  }

  /// <summary>Test design 6: reserved NOPs of one, two and three bytes, each with its warning.</summary>
  [TestCase("03", 1)]
  [TestCase("02 EA", 2)]
  [TestCase("44 EA", 2)]
  [TestCase("F4 EA", 2)]
  [TestCase("5C EA EA", 3)]
  [TestCase("FC EA EA", 3)]
  public void ReservedNop_HasItsDefinedLength(string bytes, int length) {
    var (instruction, diagnostics) = Decode("wdc65c02", 0xC000, bytes);
    Assert.That((instruction!.Value.Mnemonic, (int)instruction.Value.Length, instruction.Value.Reserved), Is.EqualTo((Mnemonic.NOP, length, true)));
    var warning = diagnostics.Single();
    Assert.That((warning.Code, warning.Severity, warning.Message, warning.ExitCode), Is.EqualTo(("PLY3460", DiagnosticSeverity.Warning, $"$C000: opcode ${Hex(bytes)[0]:X2} is a reserved {length}-byte NOP on wdc65c02", (ExitCode?)null)));
  }

  [Test]
  public void TheDocumentedNop_IsNotReserved() {
    var (instruction, diagnostics) = Decode("synertek65c02", 0xC000, "EA");
    Assert.That((instruction!.Value.Mnemonic, instruction.Value.Reserved, diagnostics.Count), Is.EqualTo((Mnemonic.NOP, false, 0)));
  }

  /// <summary>Test design 7: the first and the last opcode.</summary>
  [TestCase("wdc65c02", "FF 10 00", "BBS7 $10,$C003")]
  [TestCase("rockwell65c02", "FF 10 00", "BBS7 $10,$C003")]
  [TestCase("wdc65c02", "00", "BRK")]
  public void FirstAndLastOpcode(string cpu, string bytes, string text)
    => Assert.That(DisassemblyFormatter.Operation(Decoded(cpu, 0xC000, bytes)), Is.EqualTo(text));

  /// <summary>Test design 8: a bit branch without its offset, and without any operand byte.</summary>
  [TestCase("0F 10", 1)]
  [TestCase("0F", 0)]
  public void TruncatedBitBranch_IsPLY3411(string bytes, int available) {
    var (instruction, diagnostics) = Decode("wdc65c02", 0xC0FE, bytes);
    Assert.That(instruction, Is.Null);
    Assert.That(diagnostics.Select(item => (item.Code, item.Message, item.ExitCode)), Is.EqualTo(new[] { ("PLY3411", $"$C0FE: BBR0 needs 2 operand byte(s), {available} available", (ExitCode?)ExitCode.InvalidSource) }));
  }

  [Test]
  public void TruncatedReservedNop_IsPLY3411_WithoutTheWarning() {
    var (instruction, diagnostics) = Decode("synertek65c02", 0xC000, "5C 00");
    Assert.That((instruction, diagnostics.Single().Message), Is.EqualTo(((Mos6502Instruction?)null, "$C000: NOP needs 2 operand byte(s), 1 available")));
  }

  [Test]
  public void AddressWithoutAByte_IsPLY3412() {
    var (instruction, diagnostics) = Decode("wdc65c02", 0xC000, "EA");
    Assert.That(instruction, Is.Not.Null);
    var sink = new DiagnosticBag();
    Assert.That(_wdc.Decode(new Bytes(0xC000, 0xEA), 0xC001, sink), Is.Null);
    Assert.That((sink.Items.Single().Code, sink.Items.Single().Message, diagnostics.Count), Is.EqualTo(("PLY3412", "$C001: no byte to decode", 0)));
  }

  /// <summary>Test design 9: an image of a 65C02 profile given to the NMOS loaders, and the NMOS mode given to a 65C02 decoder.</summary>
  [Test]
  public void CpuMismatch_IsPLY3400() {
    var profile = ProfileTests.Profile(File.ReadAllText(Path.Combine(ProfileTests.Fixtures, "sum8.machine.json"))) with { Cpu = "wdc65c02" };
    var content = File.ReadAllBytes(Path.Combine(ProfileTests.Fixtures, "sum8.bin"));
    var sink = new DiagnosticBag();
    Assert.That(RawImageLoader.Load(content, new SourceArtifact("Hawkynt/Polypiler", "HEAD", "sum8.bin", Convert.ToHexStringLower(SHA256.HashData(content)), "mos6502"), profile, sink), Is.Null);
    Assert.That((sink.Items.Single().Code, sink.Items.Single().Message), Is.EqualTo(("PLY3400", "machine profile 'sum8': cpu 'wdc65c02' is not mos6502")));

    var reverse = new DiagnosticBag();
    Assert.That(_wdc.Disassemble(new Bytes(0xC000, 0xEA), 0xC000, Mos6502Decoder.Nmos, reverse), Is.Null);
    Assert.That((reverse.Items.Single().Code, reverse.Items.Single().Message), Is.EqualTo(("PLY3400", "machine profile 'wdc65c02': decoding mode 'nmos' is not supported; the decoder knows 'wdc65c02'")));
    var nmos = new DiagnosticBag();
    Assert.That(new Mos6502Decoder().Disassemble(new Bytes(0xC000, 0xEA), 0xC000, Cmos65C02Decoder.Wdc, nmos), Is.Null);
    Assert.That(nmos.Items.Single().Code, Is.EqualTo("PLY3400"));
  }

  [TestCase(Cmos65C02Decoder.Rockwell)]
  [TestCase(Cmos65C02Decoder.Synertek)]
  [TestCase("WDC65C02")]
  public void Disassemble_InAnotherVariantsMode_IsPLY3400(string mode) {
    var sink = new DiagnosticBag();
    Assert.That(_wdc.Disassemble(new Bytes(0xC000, 0xEA), 0xC000, mode, sink), Is.Null);
    Assert.That(sink.Items.Single().Code, Is.EqualTo("PLY3400"));
  }

  /// <summary>The flow kinds through the port member.</summary>
  [TestCase("80 FE", FlowKind.Jump, new ulong[] { 0xC000 }, false, "BRA $C000")]
  [TestCase("0F 10 05", FlowKind.ConditionalJump, new ulong[] { 0xC008 }, true, "BBR0 $10,$C008")]
  [TestCase("8F 10 FD", FlowKind.ConditionalJump, new ulong[] { 0xC000 }, true, "BBS0 $10,$C000")]
  [TestCase("7C 00 20", FlowKind.IndirectJump, new ulong[0], false, "JMP ($2000,X)")]
  [TestCase("DB", FlowKind.Trap, new ulong[0], false, "STP")]
  [TestCase("CB", FlowKind.Sequential, new ulong[0], true, "WAI")]
  [TestCase("4C 00 C1", FlowKind.Jump, new ulong[] { 0xC100 }, false, "JMP $C100")]
  [TestCase("6C FC FF", FlowKind.IndirectJump, new ulong[0], false, "JMP ($FFFC)")]
  [TestCase("D0 FE", FlowKind.ConditionalJump, new ulong[] { 0xC000 }, true, "BNE $C000")]
  [TestCase("20 D2 FF", FlowKind.Call, new ulong[] { 0xFFD2 }, true, "JSR $FFD2")]
  [TestCase("60", FlowKind.Return, new ulong[0], false, "RTS")]
  [TestCase("40", FlowKind.Return, new ulong[0], false, "RTI")]
  [TestCase("00", FlowKind.Trap, new ulong[0], false, "BRK")]
  [TestCase("B2 10", FlowKind.Sequential, new ulong[0], true, "LDA ($10)")]
  public void Disassemble_MapsTheFlow(string bytes, FlowKind flow, ulong[] targets, bool returns, string text) {
    var sink = new DiagnosticBag();
    var result = _wdc.Disassemble(new Bytes(0xC000, Hex(bytes)), 0xC000, Cmos65C02Decoder.Wdc, sink)!;
    Assert.That(sink.Items, Is.Empty);
    Assert.That((result.Address, result.Length, result.Flow, result.Targets.ToArray(), result.Returns, result.Text), Is.EqualTo((0xC000UL, Hex(bytes).Length, flow, targets, returns, text)));
    Assert.That(result.Payload, Is.EqualTo(_wdc.Decode(new Bytes(0xC000, Hex(bytes)), 0xC000, sink)));
    Assert.That((_wdc.Isa, _wdc.Mode, _wdc.Variant), Is.EqualTo(("mos6502", "wdc65c02", Cpu65C02Variant.Wdc)));
  }

  [Test]
  public void Disassemble_OfAReservedOpcode_IsTheNopAfterTheWarning() {
    var sink = new DiagnosticBag();
    var result = _synertek.Disassemble(new Bytes(0xC000, 0x5C, 0x00, 0x20), 0xC000, Cmos65C02Decoder.Synertek, sink)!;
    Assert.That((result.Length, result.Flow, result.Text, sink.Items.Single().Code), Is.EqualTo((3, FlowKind.Sequential, "NOP $2000", "PLY3460")));
  }

  [TestCase(0xFFFFUL, true)]
  [TestCase(0x10000UL, false)]
  public void Disassemble_AtTheEndOfTheAddressSpace(ulong address, bool decoded) {
    var sink = new DiagnosticBag();
    var result = _rockwell.Disassemble(new Bytes(0xFFFF, 0xEA), address, Cmos65C02Decoder.Rockwell, sink);
    Assert.That((result is not null, sink.Items.Select(item => item.Code)), Is.EqualTo((decoded, decoded ? Array.Empty<string>() : ["PLY3412"])));
  }

  [Test]
  public void Sweep_ContinuesAfterAReservedNopAndStopsAtAnError() {
    var sink = new DiagnosticBag();
    var instructions = _synertek.Sweep(new Bytes(0xC000, 0x07, 0x10, 0xEA, 0xAD, 0x00), 0xC000, 0xC004, sink);
    Assert.That(instructions.Select(DisassemblyFormatter.Operation), Is.EqualTo(new[] { "NOP", "BPL $BFED" }));
    Assert.That(sink.Items.Select(item => item.Code), Is.EqualTo(new[] { "PLY3460", "PLY3411" }));
    Assert.That(_synertek.Sweep(new Bytes(0xC000, 0x60), 0xC001, 0xC000, sink), Is.Empty);
  }

  [Test]
  public void OperandBytes_WrapToAddressZero() {
    var instruction = _wdc.Decode(new Wrapped(), 0xFFFF, new DiagnosticBag())!.Value;
    Assert.That((instruction.Mnemonic, instruction.Operand, instruction.BranchTarget), Is.EqualTo((Mnemonic.BBR, (ushort)0x34, (ushort?)0x0014)));
  }

  private sealed class Wrapped : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address switch { 0xFFFF => 0x0F, 0x0000 => 0x34, 0x0001 => 0x12, _ => null };

  }

  /// <summary>10 000 random inputs never throw; an instruction is returned exactly when no error was reported.</summary>
  [Test]
  public void RandomInputs_GiveAnInstructionOrAnError() {
    var random = new Random(1029);
    var codes = new HashSet<string>();
    foreach (var decoder in new[] { _wdc, _rockwell, _synertek }) {
      for (var round = 0; round < 10_000; ++round) {
        var bytes = new byte[random.Next(1, 4)];
        random.NextBytes(bytes);
        var sink = new DiagnosticBag();
        var instruction = decoder.Decode(new Bytes(0xFFFE, bytes), 0xFFFE, sink);
        Assert.That(instruction is null, Is.EqualTo(sink.Items.Any(item => item.Severity == DiagnosticSeverity.Error)), Convert.ToHexString(bytes));
        Assert.That(sink.Items, Has.Count.LessThanOrEqualTo(1));
        codes.UnionWith(sink.Items.Select(item => item.Code));
      }
    }

    Assert.That(codes, Is.EquivalentTo(new[] { "PLY3411", "PLY3460" }));
  }

  [Test]
  public void For_SelectsTheTableByCpu() {
    Assert.That(OpcodeTable.For("mos6502").Count(info => info is not null), Is.EqualTo(151));
    Assert.That(OpcodeTable.For("mos6502")[0xA9], Is.EqualTo(OpcodeTable.Lookup(0xA9)));
    Assert.That(() => OpcodeTable.For("w65c816"), Throws.ArgumentException.With.Message.StartsWith("no opcode table for cpu 'w65c816'; known are mos6502, rockwell65c02, synertek65c02, wdc65c02"));
    Assert.That(() => OpcodeTable.For(null!), Throws.ArgumentNullException);
    Assert.That(OpcodeTable.For("wdc65c02")[0x0F]!.Name, Is.EqualTo("BBR0"));
    Assert.That(OpcodeTable.For("wdc65c02")[0xA9]!.Name, Is.EqualTo("LDA"));
  }

  [Test]
  public void NullArgumentsAndAnUnknownVariant_AreRefused() {
    var source = new Bytes(0, 0xEA);
    var sink = new DiagnosticBag();
    Assert.That(() => _wdc.Decode(null!, 0, sink), Throws.ArgumentNullException);
    Assert.That(() => _wdc.Decode(source, 0, null!), Throws.ArgumentNullException);
    Assert.That(() => _wdc.Sweep(null!, 0, 0, sink), Throws.ArgumentNullException);
    Assert.That(() => _wdc.Sweep(source, 0, 0, null!), Throws.ArgumentNullException);
    Assert.That(() => _wdc.Disassemble(null!, 0, "wdc65c02", sink), Throws.ArgumentNullException);
    Assert.That(() => _wdc.Disassemble(source, 0, null!, sink), Throws.ArgumentNullException);
    Assert.That(() => _wdc.Disassemble(source, 0, "wdc65c02", null!), Throws.ArgumentNullException);
    Assert.That(() => new Cmos65C02Decoder((Cpu65C02Variant)3), Throws.TypeOf<ArgumentOutOfRangeException>());
  }

  /// <summary>The operand syntax of the new modes.</summary>
  [TestCase("12 FB", "ORA ($FB)")]
  [TestCase("7C FC FF", "JMP ($FFFC,X)")]
  [TestCase("9F FB 00", "BBS1 $FB,$C003")]
  [TestCase("97 FB", "SMB1 $FB")]
  public void Operation_WritesTheNewOperandSyntax(string bytes, string text)
    => Assert.That(DisassemblyFormatter.Operation(Decoded("wdc65c02", 0xC000, bytes)), Is.EqualTo(text));

  [Test]
  public void Format_OfABitBranch() {
    var source = new Bytes(0x0800, 0x0F, 0x10, 0x05, 0xDB);
    var sink = new DiagnosticBag();
    Assert.That(_wdc.Sweep(source, 0x0800, 0x0803, sink).Select(instruction => DisassemblyFormatter.Format(instruction, source)),
      Is.EqualTo(new[] { "0800  0F 10 05  BBR0 $10,$0808", "0803  DB        STP" }));
  }

  // The vendored sample of each variant: the opcodes with a non-empty upstream file (WDC has none for WAI and STP).
  private static IEnumerable<TestCaseData> Samples() {
    foreach (var cpu in new[] { "wdc65c02", "rockwell65c02", "synertek65c02" })
      for (var opcode = 0; opcode < 256; ++opcode)
        if (File.Exists(Path.Combine(_singleStep, cpu, $"{opcode:x2}.json")))
          yield return new TestCaseData(cpu, opcode).SetName($"Vectors_{cpu}_{opcode:X2}");
  }

  [TestCase("wdc65c02", 254)]
  [TestCase("rockwell65c02", 256)]
  [TestCase("synertek65c02", 256)]
  public void TheSample_HasAFilePerOpcode(string cpu, int files)
    => Assert.That(Directory.GetFiles(Path.Combine(_singleStep, cpu), "*.json"), Has.Length.EqualTo(files));

  /// <summary>
  /// Test design 2 against the published vectors: an instruction that does not change the flow advances the program
  /// counter by its length in every case, and changes no flag its row does not list.
  /// </summary>
  /// <summary>
  /// The reserved opcodes whose length the vectors give otherwise than the table: on the Synertek part they make the
  /// bit-instruction columns x7 and xF NOPs of 2 and 3 bytes, on the Rockwell part DB a NOP of 2 bytes, where the
  /// issue's coverage table and the 6502.org opcode notes (one-byte, one-cycle NOPs) give one byte.
  /// </summary>
  internal static readonly Dictionary<(string Cpu, int Opcode), int> VectorLengths = new[] { 0x07, 0x0F }
    .SelectMany(column => Enumerable.Range(0, 16).Select(row => (("synertek65c02", (row << 4) | column), column == 0x07 ? 2 : 3)))
    .Append((("rockwell65c02", 0xDB), 2)).Append((("synertek65c02", 0xDB), 2))
    .ToDictionary(pair => pair.Item1, pair => pair.Item2);

  [TestCaseSource(nameof(Samples))]
  public void TheRow_AgreesWithThePublishedVectors(string cpu, int opcode) {
    var info = OpcodeTable.For(cpu)[opcode]!;
    var length = VectorLengths.TryGetValue((cpu, opcode), out var published) ? published : info.Length;
    using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_singleStep, cpu, $"{opcode:x2}.json")));
    var cases = document.RootElement.EnumerateArray().ToList();
    Assert.That(cases, Has.Count.EqualTo(200));
    var flowing = info.Mode is AddressingMode.Relative or AddressingMode.ZeroPageRelative
      || info.Mnemonic is Mnemonic.JMP or Mnemonic.JSR or Mnemonic.RTS or Mnemonic.RTI or Mnemonic.BRK or Mnemonic.BRA or Mnemonic.STP or Mnemonic.WAI;
    var mask = info.Flags.Aggregate(0, (bits, flag) => bits | "CZIDB-VN".IndexOf(flag, StringComparison.Ordinal) switch { var bit and >= 0 => 1 << bit, _ => 0 });
    foreach (var test in cases) {
      var (initial, final) = (test.GetProperty("initial"), test.GetProperty("final"));
      if (!flowing)
        Assert.That((final.GetProperty("pc").GetInt32() - initial.GetProperty("pc").GetInt32()) & 0xFFFF, Is.EqualTo(length), test.GetProperty("name").GetString());
      var changed = (initial.GetProperty("p").GetInt32() ^ final.GetProperty("p").GetInt32()) & 0xCF;
      Assert.That(changed & ~mask, Is.Zero, $"{test.GetProperty("name").GetString()}: flags {changed:X2} beyond {info.Flags}");
    }
  }

}
