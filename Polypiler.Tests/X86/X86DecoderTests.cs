using System;
using System.Collections.Immutable;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.X86;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Tooling.Fuzz;

namespace Polypiler.Tests.X86;

/// <summary>Checks the protected-mode decoder's instruction model and control-flow boundary.</summary>
[TestFixture]
public sealed class X86DecoderTests {

  private readonly X86Decoder _decoder = new();

  [TestCase("8B 44 24 04", "mov eax, dword [esp+0x4]", 4, FlowKind.Sequential)]
  [TestCase("01 D8", "add eax, ebx", 2, FlowKind.Sequential)]
  [TestCase("66 B8 34 12", "mov ax, 0x1234", 4, FlowKind.Sequential)]
  [TestCase("B4 01", "mov ah, 0x01", 2, FlowKind.Sequential)]
  [TestCase("8D 04 80", "lea eax, [eax+eax*4]", 3, FlowKind.Sequential)]
  [TestCase("C2 08 00", "ret 0x0008", 3, FlowKind.Return)]
  [TestCase("FF 24 85 00 90 04 08", "jmp dword [eax*4+0x8049000]", 7, FlowKind.IndirectJump)]
  [TestCase("EE", "out dx, al", 1, FlowKind.Sequential)]
  [TestCase("CD 10", "int 0x10", 2, FlowKind.Trap)]
  [TestCase("83 C0 FF", "add eax, 0xFFFFFFFF", 3, FlowKind.Sequential)]
  public void IntegerCoreHasExactLengthTextAndFlow(string hex, string text, int length, FlowKind flow) {
    var result = this._decoder.Decode(Bytes(hex), 0x00401000, X86Mode.Protected32);
    Assert.That(result.Diagnostics, Is.Empty);
    var instruction = result.Instruction!;
    Assert.That((instruction.ToString(), instruction.Length, instruction.Flow), Is.EqualTo((text, length, flow)));
    Assert.That(instruction.Bytes, Is.EqualTo(Bytes(hex)));
  }

  [TestCase("8B 00", "eax", null, 1, 0)]
  [TestCase("8B 40 04", "eax", null, 1, 4)]
  [TestCase("8B 80 00 01 00 00", "eax", null, 1, 256)]
  [TestCase("8B 45 F8", "ebp", null, 1, -8)]
  [TestCase("8B 04 24", "esp", null, 1, 0)]
  [TestCase("8B 04 08", "eax", "ecx", 1, 0)]
  [TestCase("8B 04 48", "eax", "ecx", 2, 0)]
  [TestCase("8B 04 88", "eax", "ecx", 4, 0)]
  [TestCase("8B 04 C8", "eax", "ecx", 8, 0)]
  [TestCase("A1 00 00 01 00", null, null, 1, 65536)]
  [TestCase("8B 05 00 00 01 00", null, null, 1, 65536)]
  public void AddressOperandsPreserveBaseIndexScaleAndSignedDisplacement(string hex, string? @base, string? index, int scale, long displacement) {
    var instruction = this._decoder.Decode(Bytes(hex), 0, X86Mode.Protected32).Instruction!;
    Assert.That(instruction.Operands[1], Is.EqualTo(new X86Operand.Memory(@base, index, scale, displacement, null, 32)));
    Assert.That(instruction.AddressBits, Is.EqualTo(32));
  }

  [TestCase("8D C0", "PLY3700")]
  [TestCase("FE D0", "PLY3700")]
  [TestCase("8B 44 24", "PLY3701")]
  [TestCase("B8 78 56", "PLY3701")]
  [TestCase("", "PLY3701")]
  [TestCase("0F 01 F8", "PLY3704")]
  [TestCase("0F 38 F0 01", "PLY3705")]
  public void InvalidTruncatedAndWrongModeInstructionsAreRefused(string hex, string code) {
    var result = this._decoder.Decode(Bytes(hex), 0, X86Mode.Protected32);
    Assert.That(result.Instruction, Is.Null);
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(code));
  }

  [TestCase("D9 E8", "fld1", "float-simd")]
  [TestCase("37", "aaa", "bcd")]
  [TestCase("F0 01 18", "add", "atomic")]
  [TestCase("8E D8", "mov", "segment")]
  [TestCase("67 8B 00", "mov", "legacy-addressing")]
  [TestCase("0F A2", "cpuid", "system")]
  [TestCase("C8 00 00 03", "enter", "legacy")]
  [TestCase("9C", "pushfd", "legacy")]
  public void OpaqueGroupsKeepTheirOriginalInstruction(string hex, string mnemonic, string group) {
    var result = this._decoder.Decode(Bytes(hex), 0, X86Mode.Protected32);
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("PLY3703"));
    var instruction = result.Instruction!;
    Assert.That((instruction.Mnemonic.ToString(), instruction.Group), Is.EqualTo((mnemonic, group)));
    Assert.That(instruction.Bytes, Is.EqualTo(Bytes(hex)));
  }

  [TestCase("mov", "integer")]
  [TestCase("cpuid", "system")]
  [TestCase("fld1", "float-simd")]
  [TestCase("vaddps", "float-simd")]
  [TestCase("movsb", "string")]
  [TestCase("pext", "bmi2")]
  [TestCase("blcfill", "other-extension")]
  [TestCase("frobnicate", null)]
  public void NamedGroupsComeFromTheProfileTable(string mnemonic, string? group)
    => Assert.That(X86Groups.Of(new(mnemonic)), Is.EqualTo(group));

  [TestCase("EB FE", 0x00401000u, 0x00401000u)]
  [TestCase("EB 7F", 0xFFFFFFF0u, 0x00000071u)]
  [TestCase("EB 80", 0x00000010u, 0xFFFFFF92u)]
  public void RelativeJumpsUseTheNextAddressModulo32Bits(string hex, uint address, uint target) {
    var instruction = this._decoder.Decode(Bytes(hex), address, X86Mode.Protected32).Instruction!;
    Assert.That((instruction.Address, instruction.Flow, instruction.Target), Is.EqualTo(((ulong)address, FlowKind.Jump, (ulong?)target)));
    Assert.That(instruction.Operands.Single(), Is.EqualTo(new X86Operand.Relative(target)));
  }

  [Test]
  public void FifteenBytesCanBeAnInstructionButSixteenCannot() {
    Assert.That(this._decoder.Decode([0x90], 0, X86Mode.Protected32).Instruction!.Length, Is.EqualTo(1));
    var bytes = Enumerable.Repeat((byte)0x66, 15).Append((byte)0x90).ToArray();
    Assert.That(this._decoder.Decode(bytes.AsSpan(1), 0, X86Mode.Protected32).Instruction!.Length, Is.EqualTo(15));
    var invalid = this._decoder.Decode(bytes, 0, X86Mode.Protected32);
    Assert.That(invalid.Diagnostics.Single().Code, Is.EqualTo("PLY3702"));
  }

  [Test]
  public void AnOverlongInstructionMayContainOperandsAfterItsPrefixes() {
    var prefixes = Enumerable.Repeat((byte)0x66, 14);
    var bytes = prefixes.Concat(Bytes("B8 34 12")).ToArray();
    var result = this._decoder.Decode(bytes, 0, X86Mode.Protected32);
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("PLY3702"));
  }

  [Test]
  public void AnOperandSizePrefixDoesNotChangeAddressSize() {
    var instruction = this._decoder.Decode(Bytes("66 01 D8"), 0, X86Mode.Protected32).Instruction!;
    Assert.That((instruction.OperandBits, instruction.AddressBits), Is.EqualTo((16, 32)));
    Assert.That(instruction.Prefixes.Bytes, Is.EqualTo(new byte[] { 0x66 }));
  }

  [Test]
  public void ModeIsTakenFromTheCaller() {
    var bytes = Bytes("48 89 F8");
    var first = this._decoder.Decode(bytes, 0, X86Mode.Protected32).Instruction!;
    var second = this._decoder.Decode(bytes.AsSpan(first.Length), 1, X86Mode.Protected32).Instruction!;
    Assert.That((first.ToString(), first.Length, second.ToString(), second.Length),
      Is.EqualTo(("dec eax", 1, "mov eax, edi", 2)));
    Assert.That(this._decoder.Decode(bytes, 0, X86Mode.Long64).Diagnostics.Single().Code, Is.EqualTo("PLY3704"));
  }

  [Test]
  public void DiscoveryGetsTheSameDecodedInstructionAndTarget() {
    IDisassembler decoder = this._decoder;
    var input = new Buffer(0x1000, Bytes("E8 FB FF FF FF"));
    var sink = new DiagnosticBag();
    var actual = decoder.Disassemble(input, 0x1000, "protected32", sink)!;
    Assert.That((decoder.Isa, actual.Text, actual.Flow, actual.Returns), Is.EqualTo(("x86", "call 0x1000", FlowKind.Call, true)));
    Assert.That(actual.Targets, Is.EqualTo(new[] { 0x1000UL }));
    Assert.That(actual.Payload, Is.TypeOf<X86Instruction>());
    Assert.That(sink.Items, Is.Empty);
    Assert.That(decoder.Disassemble(input, 0x1000, "real16", sink), Is.Null);
    Assert.That(sink.Items.Single().Code, Is.EqualTo("PLY3704"));
  }

  [TestCase("90", "nop", FlowKind.Sequential, "integer", false)]
  [TestCase("B8 78 56 34 12", "mov eax, 0x12345678", FlowKind.Sequential, "integer", false)]
  [TestCase("66 83 C0 FF", "add ax, 0xFFFF", FlowKind.Sequential, "integer", false)]
  [TestCase("8A 00", "mov al, byte [eax]", FlowKind.Sequential, "integer", false)]
  [TestCase("66 8B 00", "mov ax, word [eax]", FlowKind.Sequential, "integer", false)]
  [TestCase("80 00 01", "add byte [eax], 0x01", FlowKind.Sequential, "integer", false)]
  [TestCase("8B 04 08", "mov eax, dword [eax+ecx]", FlowKind.Sequential, "integer", false)]
  [TestCase("8B 45 F8", "mov eax, dword [ebp-0x8]", FlowKind.Sequential, "integer", false)]
  [TestCase("C8 08 00 00", "enter 0x0008, 0x00", FlowKind.Sequential, "stack", false)]
  [TestCase("74 02", "je 0x401004", FlowKind.ConditionalJump, "control", false)]
  [TestCase("FF D0", "call eax", FlowKind.IndirectCall, "control", false)]
  [TestCase("EA 78 56 34 12 08 00", "jmp 0x8:0x12345678", FlowKind.IndirectJump, "segment", true)]
  [TestCase("66 EA 34 12 08 00", "jmp 0x8:0x1234", FlowKind.IndirectJump, "segment", true)]
  [TestCase("9A 78 56 34 12 08 00", "call 0x8:0x12345678", FlowKind.IndirectCall, "segment", true)]
  [TestCase("FF 28", "jmp fword [eax]", FlowKind.IndirectJump, "segment", true)]
  [TestCase("FF 18", "call fword [eax]", FlowKind.IndirectCall, "segment", true)]
  [TestCase("64 A1 00 00 00 00", "mov eax, dword [fs:0x0]", FlowKind.Sequential, "segment", true)]
  [TestCase("F0 01 18", "lock add dword [eax], ebx", FlowKind.Sequential, "atomic", true)]
  [TestCase("F3 C3", "rep ret", FlowKind.Return, "control", false)]
  [TestCase("F2 C3", "repne ret", FlowKind.Return, "control", false)]
  [TestCase("0F 01 10", "lgdt fword [eax]", FlowKind.Sequential, "system", true)]
  [TestCase("DD 00", "fld qword [eax]", FlowKind.Sequential, "float-simd", true)]
  [TestCase("DB 28", "fld tword [eax]", FlowKind.Sequential, "float-simd", true)]
  [TestCase("0F 28 00", "movaps xmm0, oword [eax]", FlowKind.Sequential, "float-simd", true)]
  [TestCase("C5 FC 28 00", "vmovaps ymm0, yword [eax]", FlowKind.Sequential, "float-simd", true)]
  [TestCase("62 F1 7C 48 28 00", "vmovaps zmm0, zword [eax]", FlowKind.Sequential, "float-simd", true)]
  [TestCase("0F 01 38", "invlpg [eax]", FlowKind.Sequential, "system", true)]
  [TestCase("0F 20 C0", "mov eax, cr0", FlowKind.Sequential, "system", true)]
  [TestCase("0F 21 C0", "mov eax, dr0", FlowKind.Sequential, "system", true)]
  [TestCase("0F 34", "sysenter", FlowKind.Trap, "system", true)]
  [TestCase("0F F7 C0", "maskmovq qword [edi], mm0, mm0", FlowKind.Sequential, "float-simd", true)]
  [TestCase("67 0F F7 C0", "maskmovq qword [di], mm0, mm0", FlowKind.Sequential, "legacy-addressing", true)]
  [TestCase("67 A4", "movsb byte [es:di], byte [si]", FlowKind.Sequential, "legacy-addressing", true)]
  public void AdditionalFormsCoverFormattingMemoryWidthsPrefixesAndFlows(string hex, string text, FlowKind flow, string group, bool opaque) {
    var result = this._decoder.Decode(Bytes(hex), 0x00401000, X86Mode.Protected32);
    var instruction = result.Instruction!;
    Assert.That((instruction.ToString(), instruction.Flow, instruction.Group), Is.EqualTo((text, flow, group)));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(opaque ? new[] { "PLY3703" } : Array.Empty<string>()));
  }

  [Test]
  public void OverlongCheckHandlesNonRedundantAndInvalidPrefixedBytes() {
    // 15 bytes with no duplicate prefix that form an invalid encoding (removed == 0).
    var distinctPrefixes = new byte[] { 0x66, 0x2E, 0xF0, 0x8D, 0xC0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
    Assert.That(this._decoder.Decode(distinctPrefixes, 0, X86Mode.Protected32).Diagnostics.Single().Code, Is.EqualTo("PLY3700"));

    // 14 duplicate 0x66 prefixes followed by invalid encoding 0x8D 0xC0: shortened form is still invalid.
    var invalidPrefixed = Enumerable.Repeat((byte)0x66, 14).Concat(Bytes("8D C0")).ToArray();
    Assert.That(this._decoder.Decode(invalidPrefixed, 0, X86Mode.Protected32).Diagnostics.Single().Code, Is.EqualTo("PLY3700"));

    // 13 duplicate 0x66 prefixes followed by a 3-byte invalid encoding: tests 15-byte invalid boundary.
    var fourteenWithTwoByteValid = Enumerable.Repeat((byte)0x66, 14).Concat(Bytes("01 D8")).ToArray();
    Assert.That(this._decoder.Decode(fourteenWithTwoByteValid, 0, X86Mode.Protected32).Diagnostics.Single().Code, Is.EqualTo("PLY3702"));
  }

  [Test]
  public void DisassembleHandlesSequentialOpaqueErrorsAndEndOfAddressSpace() {
    IDisassembler decoder = this._decoder;
    var sink = new DiagnosticBag();
    Assert.That(() => decoder.Disassemble(null!, 0, "protected32", sink), Throws.ArgumentNullException);
    Assert.That(() => decoder.Disassemble(new Buffer(0, [0x90]), 0, "protected32", null!), Throws.ArgumentNullException);

    var nop = decoder.Disassemble(new Buffer(ulong.MaxValue, [0x90]), ulong.MaxValue, "protected32", sink)!;
    Assert.That((nop.Text, nop.Targets, nop.Returns), Is.EqualTo(("nop", Array.Empty<ulong>(), false)));
    Assert.That(sink.Items, Is.Empty);

    var opaque = decoder.Disassemble(new Buffer(0x1000, Bytes("D9 E8")), 0x1000, "protected32", sink)!;
    Assert.That(opaque.Text, Is.EqualTo("fld1"));
    Assert.That(sink.Items.Single().Code, Is.EqualTo("PLY3703"));

    var errorSink = new DiagnosticBag();
    Assert.That(decoder.Disassemble(new Buffer(0x1000, Bytes("8D C0")), 0x1000, "protected32", errorSink), Is.Null);
    Assert.That(errorSink.Items.Single().Code, Is.EqualTo("PLY3700"));
  }

  [Test]
  public void PrefixesAndInstructionsImplementValueEquality() {
    var first = this._decoder.Decode(Bytes("66 01 D8"), 0x1000, X86Mode.Protected32).Instruction!;
    var same = this._decoder.Decode(Bytes("66 01 D8"), 0x1000, X86Mode.Protected32).Instruction!;
    var other = this._decoder.Decode(Bytes("01 D8"), 0x1000, X86Mode.Protected32).Instruction!;
    var locked = first.Prefixes with { Locked = true };
    var repeated = first.Prefixes with { Repeat = "rep" };

    X86Prefixes? nullPrefixes = null;
    Assert.That(first.Prefixes.Equals(same.Prefixes), Is.True);
    Assert.That(first.Prefixes.GetHashCode(), Is.EqualTo(same.Prefixes.GetHashCode()));
    Assert.That(first.Prefixes.Equals(nullPrefixes), Is.False);
    Assert.That(first.Prefixes.Equals(locked), Is.False);
    Assert.That(first.Prefixes.Equals(repeated), Is.False);
    Assert.That(first.Prefixes.Equals(other.Prefixes), Is.False);

    X86Instruction? nullInstruction = null;
    Assert.That(first.Equals(same), Is.True);
    Assert.That(first.GetHashCode(), Is.EqualTo(same.GetHashCode()));
    Assert.That(first.Equals(nullInstruction), Is.False);
    Assert.That(first.Equals(other), Is.False);
    Assert.That(first.Equals(first with { Address = 0x2000 }), Is.False);
    Assert.That(first.Equals(first with { Length = 4 }), Is.False);
    Assert.That(first.Equals(first with { Mnemonic = new("sub") }), Is.False);
    Assert.That(first.Equals(first with { Operands = [] }), Is.False);
    Assert.That(first.Equals(first with { Prefixes = other.Prefixes }), Is.False);
    Assert.That(first.Equals(first with { OperandBits = 32 }), Is.False);
    Assert.That(first.Equals(first with { AddressBits = 16 }), Is.False);
    Assert.That(first.Equals(first with { Flow = FlowKind.Jump }), Is.False);
    Assert.That(first.Equals(first with { Target = 0x1000 }), Is.False);
    Assert.That(first.Equals(first with { Group = "other" }), Is.False);
    Assert.That(first.Equals(first with { Bytes = ImmutableArray.Create<byte>(0x90) }), Is.False);
  }

  [Test]
  public void FuzzTargetVerifiesValidOpaqueErrorAndViolatedContracts() {
    var target = new X86DecodeFuzzTarget();
    Assert.That(target.Id, Is.EqualTo("x86-decode"));
    Assert.DoesNotThrow(() => target.Execute(Bytes("90")));
    Assert.DoesNotThrow(() => target.Execute(Bytes("D9 E8")));
    Assert.DoesNotThrow(() => target.Execute(Bytes("8D C0")));
    Assert.DoesNotThrow(() => target.Execute(Bytes("8B 44 24")));
    Assert.DoesNotThrow(() => target.Execute(Enumerable.Repeat((byte)0x66, 15).Append((byte)0x90).ToArray()));
    Assert.DoesNotThrow(() => target.Execute(Bytes("0F 01 F8")));

    var nop = this._decoder.Decode([0x90], 0x1000, X86Mode.Protected32).Instruction!;
    var badDiag = Diagnostic.Create(new("PLY9999", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "x", "x"), null);
    var invalidDiag = this._decoder.Decode(Bytes("8D C0"), 0x1000, X86Mode.Protected32).Diagnostics[0];
    Assert.Throws<ArgumentNullException>(() => X86DecodeFuzzTarget.Check([0x90], 0x1000, null!));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check([0x90], 0x2000, new(nop, [])));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check([0x90], 0x1000, new(nop with { Length = 0 }, [])));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check(new byte[16], 0x1000, new(nop with { Length = 16 }, [])));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check([], 0x1000, new(nop, [])));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check([0xCC], 0x1000, new(nop, [])));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check([0x90], 0x1000, new(nop, [badDiag])));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check([0x90], 0x1000, new(null, [])));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check([0x90], 0x1000, new(null, [invalidDiag, invalidDiag])));
    Assert.Throws<InvalidOperationException>(() => X86DecodeFuzzTarget.Check([0x90], 0x1000, new(null, [badDiag])));
  }

  private sealed class Buffer(ulong start, byte[] bytes) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= start && address - start < (ulong)bytes.Length ? bytes[(int)(address - start)] : null;

  }

  internal static byte[] Bytes(string hex) => Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal));

}
