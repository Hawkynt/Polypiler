using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.AArch64.Decoding;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Fuzz;
using static Polypiler.Core.Frontends.AArch64.Decoding.A64Operand;

namespace Polypiler.Tests.AArch64;

/// <summary>Checks the A64 decoder: canonical instructions, aliases, operands, groups and refusals (#915).</summary>
[TestFixture]
public sealed class A64DecoderTests {

  private const ulong At = 0x400000;
  private readonly A64Decoder _decoder = new();

  private static string Fixtures => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "aarch64", "decode");

  private A64Instruction One(uint word, ulong address = At, A64Features features = A64Features.None) {
    var result = this._decoder.Decode(word, address, features);
    Assert.That(result.Diagnostics, Is.Empty, $"{word:X8}");
    return result.Instruction!;
  }

  private string Refused(uint word, A64Features features = A64Features.None) {
    var result = this._decoder.Decode(word, At, features);
    Assert.That(result.Instruction, Is.Null, $"{word:X8}");
    return result.Diagnostics.Single().Code;
  }

  [Test]
  public void EveryRecordedFixtureWordHasTheLlvmTextFlowAndTarget() {
    using var recorded = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "a64.expected.json")));
    foreach (var row in recorded.RootElement.EnumerateArray()) {
      var word = row.GetProperty("word").GetString()!;
      var result = this._decoder.Decode(uint.Parse(word, NumberStyles.HexNumber, CultureInfo.InvariantCulture), row.GetProperty("address").GetUInt64(), A64Features.Crc);
      var instruction = result.Instruction!;
      var target = row.GetProperty("target");
      Assert.That((instruction.Alias, instruction.Flow, instruction.Target), Is.EqualTo((
        row.GetProperty("text").GetString(),
        Enum.Parse<FlowKind>(row.GetProperty("flow").GetString()!),
        target.ValueKind == JsonValueKind.Null ? null : (ulong?)target.GetUInt64())), word);
      Assert.That(result.Diagnostics.IsEmpty, Is.EqualTo(!A64Groups.IsOpaque(instruction.Group)), word);
    }
  }

  // Test design row 2: one word per alias family keeps its canonical mnemonic.
  [TestCase(0xEB01001Fu, "cmp x0, x1", A64Mnemonic.Subs)]
  [TestCase(0x2B01001Fu, "cmn w0, w1", A64Mnemonic.Adds)]
  [TestCase(0xF100041Fu, "cmp x0, #1", A64Mnemonic.Subs)]
  [TestCase(0x3100041Fu, "cmn w0, #1", A64Mnemonic.Adds)]
  [TestCase(0xEA01001Fu, "tst x0, x1", A64Mnemonic.Ands)]
  [TestCase(0xF240001Fu, "tst x0, #0x1", A64Mnemonic.Ands)]
  [TestCase(0xAA0103E0u, "mov x0, x1", A64Mnemonic.Orr)]
  [TestCase(0x910003E0u, "mov x0, sp", A64Mnemonic.Add)]
  [TestCase(0x9100001Fu, "mov sp, x0", A64Mnemonic.Add)]
  [TestCase(0x12800000u, "mov w0, #-1", A64Mnemonic.Movn)]
  [TestCase(0xD2800020u, "mov x0, #1", A64Mnemonic.Movz)]
  [TestCase(0xB200F3E0u, "mov x0, #6148914691236517205", A64Mnemonic.Orr)]
  [TestCase(0xB2400FE0u, "orr x0, xzr, #0xf", A64Mnemonic.Orr)]
  [TestCase(0xAA2103E0u, "mvn x0, x1", A64Mnemonic.Orn)]
  [TestCase(0xD37FF800u, "lsl x0, x0, #1", A64Mnemonic.Ubfm)]
  [TestCase(0xD341FC00u, "lsr x0, x0, #1", A64Mnemonic.Ubfm)]
  [TestCase(0x9341FC00u, "asr x0, x0, #1", A64Mnemonic.Sbfm)]
  [TestCase(0xD3441C00u, "ubfx x0, x0, #4, #4", A64Mnemonic.Ubfm)]
  [TestCase(0x93441C00u, "sbfx x0, x0, #4, #4", A64Mnemonic.Sbfm)]
  [TestCase(0xB37C0C00u, "bfi x0, x0, #4, #4", A64Mnemonic.Bfm)]
  [TestCase(0xB3441C00u, "bfxil x0, x0, #4, #4", A64Mnemonic.Bfm)]
  [TestCase(0x9A9F17E0u, "cset x0, eq", A64Mnemonic.Csinc)]
  [TestCase(0xDA9F13E0u, "csetm x0, eq", A64Mnemonic.Csinv)]
  [TestCase(0x9A810420u, "cinc x0, x1, ne", A64Mnemonic.Csinc)]
  [TestCase(0x9B017C00u, "mul x0, x0, x1", A64Mnemonic.Madd)]
  [TestCase(0x9B01FC00u, "mneg x0, x0, x1", A64Mnemonic.Msub)]
  [TestCase(0xCB0103E0u, "neg x0, x1", A64Mnemonic.Sub)]
  [TestCase(0xEB0103E0u, "negs x0, x1", A64Mnemonic.Subs)]
  [TestCase(0xDA0103E0u, "ngc x0, x1", A64Mnemonic.Sbc)]
  [TestCase(0x93C11000u, "extr x0, x0, x1, #4", A64Mnemonic.Extr)]
  [TestCase(0x93C01000u, "ror x0, x0, #4", A64Mnemonic.Extr)]
  [TestCase(0x9AC12000u, "lsl x0, x0, x1", A64Mnemonic.Lslv)]
  [TestCase(0x9B217C00u, "smull x0, w0, w1", A64Mnemonic.Smaddl)]
  [TestCase(0x9BA1FC00u, "umnegl x0, w0, w1", A64Mnemonic.Umsubl)]
  [TestCase(0x13001C00u, "sxtb w0, w0", A64Mnemonic.Sbfm)]
  [TestCase(0x93400C00u, "sbfx x0, x0, #0, #4", A64Mnemonic.Sbfm)]
  [TestCase(0x13000C00u, "sbfx w0, w0, #0, #4", A64Mnemonic.Sbfm)]
  [TestCase(0x93407C00u, "sxtw x0, w0", A64Mnemonic.Sbfm)]
  [TestCase(0x53001C00u, "uxtb w0, w0", A64Mnemonic.Ubfm)]
  [TestCase(0xD3401C00u, "ubfx x0, x0, #0, #8", A64Mnemonic.Ubfm)]
  public void AnAliasKeepsItsCanonicalInstruction(uint word, string text, A64Mnemonic mnemonic) {
    var instruction = this.One(word);
    Assert.That((instruction.Alias, instruction.Mnemonic, instruction.Group), Is.EqualTo((text, mnemonic, "integer")));
  }

  // Test design row 3.
  [TestCase(0x0B020020u, false, "add w0, w1, w2")]
  [TestCase(0x8B020020u, true, "add x0, x1, x2")]
  public void TheWidthFollowsSf(uint word, bool is64, string text) {
    var instruction = this.One(word);
    Assert.That((instruction.Is64Bit, instruction.Alias), Is.EqualTo((is64, text)));
    Assert.That(instruction.Operands, Is.EqualTo(new A64Operand[] {
      new Register(0, RegisterRole.General) { Bits = is64 ? 64 : 32 }, new Register(1, RegisterRole.General) { Bits = is64 ? 64 : 32 },
      new Shifted(2, A64Shift.Lsl, 0) { Bits = is64 ? 64 : 32 } }));
  }

  [Test]
  public void RegisterThirtyOneIsTheStackPointerOrTheZeroRegisterByPosition() {
    var add = this.One(0x910003FFu); // mov sp, sp
    Assert.That(add.Operands.Take(2), Is.EqualTo(new A64Operand[] { new Register(31, RegisterRole.StackPointer), new Register(31, RegisterRole.StackPointer) }));
    var orr = this.One(0xAA1F03E0u); // mov x0, xzr
    Assert.That(orr.Operands[1], Is.EqualTo(new Register(31, RegisterRole.Zero)));
    Assert.That(orr.Alias, Is.EqualTo("mov x0, xzr"));
  }

  // Test design row 4: the addressing modes.
  [TestCase(0xF9400420u, "ldr x0, [x1, #8]", AddressMode.Offset, 8L)]
  [TestCase(0xF8408C20u, "ldr x0, [x1, #8]!", AddressMode.PreIndex, 8L)]
  [TestCase(0xF8408420u, "ldr x0, [x1], #8", AddressMode.PostIndex, 8L)]
  [TestCase(0xF85F8020u, "ldur x0, [x1, #-8]", AddressMode.Unscaled, -8L)]
  [TestCase(0xF8408820u, "ldtr x0, [x1, #8]", AddressMode.Unprivileged, 8L)]
  [TestCase(0xA9408420u, "ldp x0, x1, [x1, #8]", AddressMode.Offset, 8L)]
  [TestCase(0xA8C08420u, "ldp x0, x1, [x1], #8", AddressMode.PostIndex, 8L)]
  [TestCase(0xA9BF7BFDu, "stp x29, x30, [sp, #-16]!", AddressMode.PreIndex, -16L)]
  public void AnImmediateAddressingModeKeepsItsOffset(uint word, string text, AddressMode mode, long offset) {
    var instruction = this.One(word);
    var memory = (Memory)instruction.Operands[^1];
    Assert.That((instruction.Alias, memory.Mode, memory.Offset), Is.EqualTo((text, mode, (A64Operand)new Immediate((ulong)offset))));
    Assert.That(memory.Size, Is.EqualTo(8));
  }

  [TestCase(0xF8607820u, "ldr x0, [x1, x0, lsl #3]")]
  [TestCase(0xF8606820u, "ldr x0, [x1, x0]")]
  [TestCase(0xF8604820u, "ldr x0, [x1, w0, uxtw]")]
  [TestCase(0xF860C820u, "ldr x0, [x1, w0, sxtw]")]
  [TestCase(0xF860F820u, "ldr x0, [x1, x0, sxtx #3]")]
  [TestCase(0x38607820u, "ldrb w0, [x1, x0, lsl #0]")]
  [TestCase(0x38606820u, "ldrb w0, [x1, x0]")]
  [TestCase(0xF8206820u, "str x0, [x1, x0]")]
  [TestCase(0xF8000820u, "sttr x0, [x1]")]
  [TestCase(0xF8000020u, "stur x0, [x1]")]
  [TestCase(0xF8008420u, "str x0, [x1], #8")]
  [TestCase(0xF8400C20u, "ldr x0, [x1, #0]!")]
  public void ARegisterOffsetPrintsItsExtendAndScale(uint word, string text) => Assert.That(this.One(word).Alias, Is.EqualTo(text));

  [TestCase(0x9AC12800u, "asr x0, x0, x1", A64Mnemonic.Asrv)]
  [TestCase(0x9AC12C00u, "ror x0, x0, x1", A64Mnemonic.Rorv)]
  [TestCase(0x9AC12400u, "lsr x0, x0, x1", A64Mnemonic.Lsrv)]
  [TestCase(0x9AC10800u, "udiv x0, x0, x1", A64Mnemonic.Udiv)]
  [TestCase(0x9AC10C00u, "sdiv x0, x0, x1", A64Mnemonic.Sdiv)]
  public void ATwoSourceInstructionKeepsItsCanonicalName(uint word, string text, A64Mnemonic mnemonic) {
    var instruction = this.One(word);
    Assert.That((instruction.Alias, instruction.Mnemonic), Is.EqualTo((text, mnemonic)));
  }

  [Test]
  public void ARegisterOffsetAndALiteralAreAddresses() {
    var indexed = this.One(0xF861D820u);
    Assert.That(indexed.Alias, Is.EqualTo("ldr x0, [x1, w1, sxtw #3]"));
    Assert.That(indexed.Operands[1], Is.EqualTo(new Memory(1, new Extended(1, A64Extend.Sxtw, 3) { Bits = 32 }, AddressMode.RegisterOffset) { Size = 8 }));
    var literal = this.One(0x58000040u, 0x1000);
    Assert.That(literal.Alias, Is.EqualTo("ldr x0, #8"));
    Assert.That(literal.Operands[1], Is.EqualTo(new Memory(Memory.ProgramCounter, new Label(0x1008), AddressMode.Literal) { Size = 8 }));
    var plain = this.One(0xF9400020u);
    Assert.That(((Memory)plain.Operands[1]).Offset, Is.Null);
    Assert.That(plain.Alias, Is.EqualTo("ldr x0, [x1]"));
  }

  [TestCase(0x39400020u, "ldrb w0, [x1]", 1, false)]
  [TestCase(0x39800020u, "ldrsb x0, [x1]", 1, true)]
  [TestCase(0x79C00020u, "ldrsh w0, [x1]", 2, false)]
  [TestCase(0xB9800020u, "ldrsw x0, [x1]", 4, true)]
  [TestCase(0x79000020u, "strh w0, [x1]", 2, false)]
  [TestCase(0xB9000020u, "str w0, [x1]", 4, false)]
  [TestCase(0x29400420u, "ldp w0, w1, [x1]", 4, false)]
  [TestCase(0x69400420u, "ldpsw x0, x1, [x1]", 4, true)]
  [TestCase(0x28400420u, "ldnp w0, w1, [x1]", 4, false)]
  [TestCase(0xA8000420u, "stnp x0, x1, [x1]", 8, true)]
  public void EveryAccessSizeHasItsWidth(uint word, string text, int size, bool is64) {
    var instruction = this.One(word);
    Assert.That((instruction.Alias, ((Memory)instruction.Operands[^1]).Size, instruction.Is64Bit), Is.EqualTo((text, size, is64)));
  }

  [TestCase(0xF98000A0u, "prfm pldl1keep, [x5]")]
  [TestCase(0xF8BF7BE0u, "prfm pldl1keep, [sp, xzr, lsl #3]")]
  [TestCase(0xF88010A0u, "prfum pldl1keep, [x5, #1]")]
  [TestCase(0xD8000040u, "prfm pldl1keep, #8")]
  [TestCase(0xF98000BFu, "prfm #31, [x5]")]
  public void APrefetchNamesItsOperation(uint word, string text) {
    var instruction = this.One(word);
    Assert.That(instruction.Alias, Is.EqualTo(text));
    Assert.That(instruction.Operands[0], Is.TypeOf<Immediate>());
  }

  // Test design row 5.
  [TestCase(0x1E212800u, "float-simd", "fadd s0, s0, s1", A64Features.None)]
  [TestCase(0xC85F7C20u, "atomic", "ldxr x0, [x1]", A64Features.None)]
  [TestCase(0xD53BE040u, "system", "mrs x0, CNTVCT_EL0", A64Features.None)]
  [TestCase(0x1AC04000u, "crc", "crc32b w0, w0, w0", A64Features.Crc)]
  [TestCase(0xD5248061u, "system", "mrs x1, S0_4_C8_C0_3", A64Features.None)]
  [TestCase(0xD506EF60u, "system", "msr S0_6_C14_C15_3, x0", A64Features.None)]
  [TestCase(0xD56B7614u, "system", "mrrs x20, x21, S1_3_C7_C6_0", A64Features.None)]
  [TestCase(0xD54B761Fu, "system", "sysp #3, c7, c6, #0", A64Features.None)]
  [TestCase(0xD5547612u, "system", "msrr S2_4_C7_C6_0, x18, x19", A64Features.None)]
  [TestCase(0xD54C761Fu, "system", "sysp #4, c7, c6, #0", A64Features.None)]
  [TestCase(0x3D400020u, "float-simd", "ldr b0, [x1]", A64Features.None)]
  [TestCase(0xDAC01820u, "system", "ctz x0, x1", A64Features.None)]
  [TestCase(0xD9400000u, "atomic", "ldapur x0, [x0]", A64Features.None)]
  [TestCase(0xF8200020u, "atomic", "ldadd x0, x0, [x1]", A64Features.None)]
  [TestCase(0xF8200420u, "system", "ldraa x0, [x1]", A64Features.None)]
  [TestCase(0xD9200000u, "system", "stzgm x0, [x0]", A64Features.None)]
  [TestCase(0x19000000u, "atomic", "stlurb w0, [x0]", A64Features.None)]
  [TestCase(0x69000420u, "system", "stgp x0, x1, [x1]", A64Features.None)]
  [TestCase(0xF8A06838u, "system", "rprfm #16, x0, [x1]", A64Features.None)]
  [TestCase(0xBA000400u, "system", "rmif x0, #0, #0", A64Features.None)]
  [TestCase(0xBAC00000u, "system", "subps x0, x0, x0", A64Features.None)]
  [TestCase(0x9AC13000u, "system", "pacga x0, x0, x1", A64Features.None)]
  [TestCase(0xDAC10000u, "system", "pacia x0, x0", A64Features.None)]
  public void AnOpaqueGroupIsKeptWithAWarning(uint word, string group, string text, A64Features features) {
    var result = this._decoder.Decode(word, At, features);
    Assert.That((result.Instruction!.Group, result.Instruction.Alias), Is.EqualTo((group, text)));
    var warning = result.Diagnostics.Single();
    Assert.That((warning.Code, warning.Severity), Is.EqualTo(("PLY3852", DiagnosticSeverity.Warning)));
    Assert.That(warning.Message, Does.Contain($"group '{group}'"));
  }

  [Test]
  public void ACrcInstructionIsCanonicalAndNeedsItsFeature() {
    var result = this._decoder.Decode(0x9AC24C20u, At, A64Features.Crc);
    Assert.That((result.Instruction!.Mnemonic, result.Instruction.Alias), Is.EqualTo((A64Mnemonic.Crc32x, "crc32x w0, w1, x2")));
    var refused = this._decoder.Decode(0x9AC24C20u, At);
    Assert.That(refused.Diagnostics.Single().Message, Is.EqualTo("'crc32x' at 0x400000 requires CPU feature 'crc'"));
    Assert.That(this.Refused(0x1AC24C20u, A64Features.Crc), Is.EqualTo("PLY3850")); // crc32x needs sf = 1
    Assert.That(this.Refused(0x9AC24020u, A64Features.Crc), Is.EqualTo("PLY3850")); // crc32b with sf = 1
  }

  // Test design row 6.
  [TestCase(0xD503201Fu, "nop", 0UL)]
  [TestCase(0xD503233Fu, "hint #25", 25UL)]
  [TestCase(0xD503245Fu, "hint #34", 34UL)]
  [TestCase(0xD503203Fu, "yield", 1UL)]
  [TestCase(0xD503229Fu, "csdb", 20UL)]
  [TestCase(0xD503261Fu, "stshh keep", 48UL)]
  [TestCase(0xD503205Fu, "wfe", 2UL)]
  [TestCase(0xD503207Fu, "wfi", 3UL)]
  [TestCase(0xD503209Fu, "sev", 4UL)]
  [TestCase(0xD50320BFu, "sevl", 5UL)]
  [TestCase(0xD50320DFu, "dgh", 6UL)]
  [TestCase(0xD503263Fu, "stshh strm", 49UL)]
  [TestCase(0xD503265Fu, "shuh", 50UL)]
  [TestCase(0xD503267Fu, "shuh ph", 51UL)]
  [TestCase(0xD503269Fu, "stcph", 52UL)]
  public void TheHintSpaceIsANoOpWithItsNumber(uint word, string text, ulong number) {
    var instruction = this.One(word);
    Assert.That((instruction.Mnemonic, instruction.Alias, instruction.Flow), Is.EqualTo((A64Mnemonic.Hint, text, FlowKind.Sequential)));
    Assert.That(instruction.Operands, Is.EqualTo(new A64Operand[] { new Immediate(number) }));
  }

  // Test design row 7.
  [TestCase(0xB2400000u, 0x1UL)]
  [TestCase(0xB200F000u, 0x5555555555555555UL)]
  [TestCase(0xB240F800u, 0x7FFFFFFFFFFFFFFFUL)]
  [TestCase(0x3200F3E0u, 0x55555555UL)]
  public void ALogicalImmediateIsExpanded(uint word, ulong value) =>
    Assert.That(this.One(word).Operands[2], Is.EqualTo(new Immediate(value)));

  [TestCase(0x3200FFE0u)] // N = 0, imms = 111111: no element size
  [TestCase(0x3240001Fu)] // N = 1 in a 32-bit instruction
  [TestCase(0xB240FC00u)] // 64 ones: all ones is not encodable
  public void AReservedLogicalImmediateIsUnallocated(uint word) => Assert.That(this.Refused(word), Is.EqualTo("PLY3850"));

  // Test design row 8.
  [TestCase(0xD2800020u, 0)]
  [TestCase(0xD2A00020u, 16)]
  [TestCase(0xD2C00020u, 32)]
  [TestCase(0xD2E00020u, 48)]
  [TestCase(0xF2A00020u, 16)]
  public void AMoveWideKeepsItsShift(uint word, int shift) {
    var instruction = this.One(word);
    Assert.That(instruction.Operands.Skip(1), Is.EqualTo(new A64Operand[] { new Immediate(1UL << shift), new Immediate((ulong)shift) }));
  }

  [TestCase(0x52C00020u)]
  [TestCase(0x72E00020u)]
  [TestCase(0x32800020u)]
  public void AMoveWideBeyondTheRegisterOrWithOpcOneIsUnallocated(uint word) => Assert.That(this.Refused(word), Is.EqualTo("PLY3850"));

  [Test]
  public void MovkAndMovnTextFollowTheAliasRules() {
    Assert.That(this.One(0xF2A00020u).Alias, Is.EqualTo("movk x0, #1, lsl #16"));
    Assert.That(this.One(0x92A00020u).Alias, Is.EqualTo("mov x0, #-65537"));
    Assert.That(this.One(0x12BFFFE0u).Alias, Is.EqualTo("movn w0, #65535, lsl #16"));
    Assert.That(this.One(0x92800000u).Alias, Is.EqualTo("mov x0, #-1"));
    Assert.That(this.One(0x52800000u).Alias, Is.EqualTo("mov w0, #0"));
    Assert.That(this.One(0x320043FFu).Alias, Is.EqualTo("orr wsp, wzr, #0x1ffff"));
  }

  // Test design row 9: targets wrap modulo 2^64.
  [TestCase(0x15FFFFFFu, 0x1000UL, 0x8000FFCUL, FlowKind.Jump)]
  [TestCase(0x16000000u, 0x1000UL, 0xFFFFFFFFF8001000UL, FlowKind.Jump)]
  [TestCase(0x94000001u, 0x1000UL, 0x1004UL, FlowKind.Call)]
  [TestCase(0x547FFFE0u, 0x1000UL, 0x100FFCUL, FlowKind.ConditionalJump)]
  [TestCase(0x54800000u, 0x1000UL, 0xFFFFFFFFFFF01000UL, FlowKind.ConditionalJump)]
  [TestCase(0x3603FFE0u, 0x1000UL, 0x8FFCUL, FlowKind.ConditionalJump)]
  [TestCase(0x36040000u, 0x1000UL, 0xFFFFFFFFFFFF9000UL, FlowKind.ConditionalJump)]
  [TestCase(0xB4000040u, 0xFFFFFFFFFFFFFFFCUL, 0x4UL, FlowKind.ConditionalJump)]
  public void ABranchTargetIsRelativeToItsAddress(uint word, ulong address, ulong target, FlowKind flow) {
    var instruction = this.One(word, address);
    Assert.That((instruction.Target, instruction.Flow), Is.EqualTo(((ulong?)target, flow)));
    Assert.That(instruction.Operands[^1], Is.EqualTo(new Label(target)));
  }

  [Test]
  public void AConditionalBranchKeepsItsCondition() {
    var instruction = this.One(0x5400004Bu);
    Assert.That((instruction.Alias, instruction.Condition, instruction.Mnemonic), Is.EqualTo(("b.lt #8", (A64Condition?)A64Condition.Lt, A64Mnemonic.BCond)));
    Assert.That(this._decoder.Decode(0x54000050u, At).Instruction!.Group, Is.EqualTo("system")); // BC.cond
    Assert.That(this.Refused(0x55000040u), Is.EqualTo("PLY3850"));
  }

  // Test design row 10.
  [TestCase(0x36000000u, 0, "tbz w0, #0, #0")]
  [TestCase(0x36F80000u, 31, "tbz w0, #31, #0")]
  [TestCase(0xB6000000u, 32, "tbz x0, #32, #0")]
  [TestCase(0xB7F80000u, 63, "tbnz x0, #63, #0")]
  public void ATestBranchKeepsItsBitNumber(uint word, int bit, string text) {
    var instruction = this.One(word);
    Assert.That((instruction.Alias, instruction.Operands[1]), Is.EqualTo((text, (A64Operand)new Immediate((ulong)bit))));
  }

  [TestCase(0xD61F0020u, "br x1", FlowKind.IndirectJump)]
  [TestCase(0xD61F03C0u, "br x30", FlowKind.Return)]
  [TestCase(0xD63F0020u, "blr x1", FlowKind.IndirectCall)]
  [TestCase(0xD65F03C0u, "ret", FlowKind.Return)]
  [TestCase(0xD65F0020u, "ret x1", FlowKind.Return)]
  [TestCase(0xD4000021u, "svc #0x1", FlowKind.Trap)]
  [TestCase(0xD4200000u, "brk #0", FlowKind.Trap)]
  [TestCase(0x00000005u, "udf #5", FlowKind.Trap)]
  public void ARegisterBranchOrExceptionHasItsFlow(uint word, string text, FlowKind flow) {
    var instruction = this.One(word);
    Assert.That((instruction.Alias, instruction.Flow, instruction.Target), Is.EqualTo((text, flow, (ulong?)null)));
  }

  [TestCase(0xD4000002u, "system")] // hvc
  [TestCase(0xD4400000u, "system")] // hlt
  [TestCase(0xD69F03E0u, "system")] // eret
  [TestCase(0xD71F0820u, "system")] // braa
  [TestCase(0xD5033F9Fu, "system")] // dsb sy
  [TestCase(0x5400001Fu, "system")] // bc.eq... o0 = 1 with cond
  public void SystemInstructionsAreOpaque(uint word, string group) =>
    Assert.That(this._decoder.Decode(word, At).Instruction?.Group, Is.EqualTo(group).Or.Null);

  [TestCase(0xD53B4200u, "mrs x0, NZCV", A64Mnemonic.Mrs)]
  [TestCase(0xD51B4200u, "msr NZCV, x0", A64Mnemonic.Msr)]
  public void NzcvMovesAreFlagsInstructions(uint word, string text, A64Mnemonic mnemonic) {
    var instruction = this.One(word);
    Assert.That((instruction.Alias, instruction.Mnemonic, instruction.Group), Is.EqualTo((text, mnemonic, "flags")));
  }

  [TestCase(0x7A41A804u, "ccmp w0, #1, #4, ge", A64Condition.Ge)]
  [TestCase(0xBA411004u, "ccmn x0, x1, #4, ne", A64Condition.Ne)]
  public void AConditionalCompareKeepsItsFlagsAndCondition(uint word, string text, A64Condition condition) {
    var instruction = this.One(word);
    Assert.That((instruction.Alias, instruction.Condition, instruction.Operands[^1]), Is.EqualTo((text, (A64Condition?)condition, (A64Operand)new NzcvImmediate(4))));
  }

  [TestCase(0x9A811020u, "csel x0, x1, x1, ne")]
  [TestCase(0x9A81E420u, "csinc x0, x1, x1, al")]
  [TestCase(0xDA811420u, "cneg x0, x1, eq")]
  [TestCase(0xDA811020u, "cinv x0, x1, eq")]
  [TestCase(0xDA9F17E0u, "cneg x0, xzr, eq")]
  [TestCase(0x1A821020u, "csel w0, w1, w2, ne")]
  public void ConditionalSelectAliasesNeedEqualSourcesAndARealCondition(uint word, string text) =>
    Assert.That(this.One(word).Alias, Is.EqualTo(text));

  [TestCase(0x8B214020u, "add x0, x1, w1, uxtw")]
  [TestCase(0x8B216020u, "add x0, x1, x1, uxtx")]
  [TestCase(0x8B2163E0u, "add x0, sp, x1")]
  [TestCase(0x8B2167E0u, "add x0, sp, x1, lsl #1")]
  [TestCase(0x0B214FE0u, "add w0, wsp, w1, lsl #3")]
  [TestCase(0x0B2143E0u, "add w0, wsp, w1")]
  [TestCase(0xEB21C3FFu, "cmp sp, w1, sxtw")]
  [TestCase(0xAB2163FFu, "cmn sp, x1")]
  [TestCase(0x8B21E020u, "add x0, x1, x1, sxtx")]
  public void AnExtendedRegisterPrefersLslAtTheStackPointer(uint word, string text) =>
    Assert.That(this.One(word).Alias, Is.EqualTo(text));

  [TestCase(0x8B6103E0u)] // add extended with opt = 01
  [TestCase(0x8B217420u)] // imm3 = 5
  [TestCase(0x8BC10020u)] // shift = 11
  [TestCase(0x0B018020u)] // 32-bit amount 32
  [TestCase(0x0A018020u)] // 32-bit logical amount 32
  [TestCase(0x7A400810u)] // ccmp with o3 set
  [TestCase(0x3A400000u + (1u << 10))] // ccmn o2
  [TestCase(0x1A800820u)] // csel op2 = 2
  [TestCase(0x3A800020u)] // csel S = 1
  [TestCase(0x5AC00C20u)] // rev with opcode 3, sf = 0
  [TestCase(0x7AC00020u)] // 1-source S = 1
  [TestCase(0x1B210000u)] // smaddl with sf = 0
  [TestCase(0x9B418000u)] // smulh with o0 = 1
  [TestCase(0x9B410000u)] // smulh with Ra = 0
  [TestCase(0x9B610000u)] // op31 = 011
  [TestCase(0x3B000000u)] // 3-source op54 = 01
  [TestCase(0xFFFFFFFFu)]
  [TestCase(0x1E000000u + 0x00000000u)]
  [TestCase(0x00200000u)]
  [TestCase(0x38E00000u + (2u << 10) + 0u)] // register offset with option 000
  [TestCase(0xF8E00820u)]
  [TestCase(0x78C00C20u + 0x40000000u)] // ldrsh pre-index with size 11 opc 11
  [TestCase(0xF9C00020u)] // size 11 opc 11 unsigned offset
  [TestCase(0xF8808C20u)] // prfm with pre-index
  [TestCase(0xE8400420u)] // ldp opc = 11
  [TestCase(0x68000420u)] // stnp with opc 01
  [TestCase(0x13800000u + (1u << 21))] // extr with o0
  [TestCase(0x93C08000u - 0x80000000u)] // extr sf = 0 with N mismatch
  [TestCase(0x13C08000u)] // extr imms >= 32 in 32-bit
  [TestCase(0x33400000u)] // bfm with N mismatch
  [TestCase(0x53008000u - 0x40000000u + 0x60000000u)] // bitfield opc 11
  [TestCase(0x13200000u)] // sbfm 32-bit with immr >= 32
  [TestCase(0x11800000u)] // add immediate with sh 10... reserved
  [TestCase(0xD65F0000u + (1u << 10))] // ret with op3 nonzero
  [TestCase(0xD6000000u + (7u << 21))] // branch register opc 0111
  [TestCase(0xD4000003u + (1u << 21))]
  [TestCase(0xD4A00000u)] // exception opc 101 ll 00
  [TestCase(0x04000000u)] // SVE space with no instruction
  [TestCase(0x02000000u)] // op0 = 0001
  [TestCase(0x80000000u)] // SME space, which AsmArm64 reads as UDF
  [TestCase(0xF4000000u)] // branches class, op0 = 111
  [TestCase(0x74000000u)] // branches class, op0 = 011
  [TestCase(0x56000000u)] // conditional branch with bit 25
  [TestCase(0xD4000004u)] // exception with bits 4:2 set
  [TestCase(0xF8C00C20u)] // size 11 opc 11, pre-index
  [TestCase(0xF8C00420u)] // size 11 opc 11, post-index
  [TestCase(0xF8600820u)] // register offset with option 000
  [TestCase(0xF8808820u)] // prfm, unprivileged
  [TestCase(0x1A200000u)] // register class op2 = 0001
  [TestCase(0x1AE00000u)] // register class op2 = 0111
  [TestCase(0xD574761Fu)] // mrrs with an odd first register
  [TestCase(0xD5547613u)] // msrr with an odd first register
  [TestCase(0xD554761Fu)] // msrr of no register
  [TestCase(0xD54C7613u)] // sysp with an odd first register
  public void AnUnallocatedEncodingIsRefused(uint word) => Assert.That(this.Refused(word), Is.EqualTo("PLY3850"));

  [Test]
  public void ARefusalNamesTheWordAndAddress() {
    var result = this._decoder.Decode(0xFFFFFFFFu, At);
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo("word 0xFFFFFFFF at 0x400000 is not an allocated A64 instruction"));
  }

  // Test design rows 12 and 13.
  [Test]
  public void TruncatedMisalignedAndForeignInputIsRefused() {
    var nop = new byte[] { 0x1F, 0x20, 0x03, 0xD5 };
    var truncated = this._decoder.Decode(nop.AsSpan(0, 3), At);
    Assert.That((truncated.Instruction, truncated.Diagnostics.Single().Message), Is.EqualTo(((A64Instruction?)null, "instruction at 0x400000 is truncated (3 of 4 byte(s))")));
    Assert.That(this._decoder.Decode([], At).Diagnostics.Single().Code, Is.EqualTo("PLY3851"));
    var misaligned = this._decoder.Decode(nop, 0x400002);
    Assert.That(misaligned.Diagnostics.Single().Message, Is.EqualTo("address 0x400002 is not aligned to 4"));
    var thumb = this._decoder.Decode(nop, At, "thumb", ByteOrder.Little);
    Assert.That(thumb.Diagnostics.Single().Message, Is.EqualTo("mode 'thumb' or byte order 'little' is not supported for ISA 'aarch64'"));
    Assert.That(this._decoder.Decode(nop, At, A64Decoder.Mode, ByteOrder.Big).Diagnostics.Single().Code, Is.EqualTo("PLY3854"));
    Assert.That(() => this._decoder.Decode(nop, At, null!, ByteOrder.Little), Throws.ArgumentNullException);
    Assert.That(() => this._decoder.Decode(0xD503201Fu, 2), Throws.ArgumentException);
    Assert.That(this._decoder.Decode(nop, At, A64Decoder.Mode, ByteOrder.Little).Instruction!.Alias, Is.EqualTo("nop"));
  }

  [Test]
  public void TheDisassemblerPortReportsFlowTargetsAndDiagnostics() {
    IDisassembler decoder = this._decoder;
    var sink = new DiagnosticBag();
    Assert.That(decoder.Isa, Is.EqualTo("aarch64"));
    var call = decoder.Disassemble(new Buffer(0x1000, [0x01, 0x00, 0x00, 0x94]), 0x1000, "a64", sink)!;
    Assert.That((call.Text, call.Flow, call.Returns, call.Length), Is.EqualTo(("bl #4", FlowKind.Call, true, 4)));
    Assert.That(call.Targets, Is.EqualTo(new[] { 0x1004UL }));
    Assert.That(call.Payload, Is.TypeOf<A64Instruction>());
    var nop = decoder.Disassemble(new Buffer(0x1000, [0x1F, 0x20, 0x03, 0xD5]), 0x1000, "a64", sink)!;
    Assert.That((nop.Targets, nop.Returns), Is.EqualTo((Array.Empty<ulong>(), false)));
    Assert.That(sink.Items, Is.Empty);
    Assert.That(decoder.Disassemble(new Buffer(ulong.MaxValue - 3, [0x1F, 0x20, 0x03, 0xD5]), ulong.MaxValue - 3, "a64", sink)!.Text, Is.EqualTo("nop"));
    Assert.That(decoder.Disassemble(new Buffer(0x1000, [0x1F, 0x20]), 0x1000, "a64", sink), Is.Null);
    Assert.That(sink.Items.Single().Code, Is.EqualTo("PLY3851"));
    var opaque = new DiagnosticBag();
    Assert.That(decoder.Disassemble(new Buffer(0x1000, [0x00, 0x28, 0x21, 0x1E]), 0x1000, "a64", opaque)!.Text, Is.EqualTo("fadd s0, s0, s1"));
    Assert.That(opaque.Items.Single().Code, Is.EqualTo("PLY3852"));
    Assert.That(() => decoder.Disassemble(null!, 0, "a64", sink), Throws.ArgumentNullException);
    Assert.That(() => decoder.Disassemble(new Buffer(0, []), 0, "a64", null!), Throws.ArgumentNullException);
  }

  [Test]
  public void InstructionsCompareByAddressAndEncoding() {
    var first = this.One(0xD503201Fu);
    var same = this.One(0xD503201Fu);
    var other = this.One(0xD503201Fu, At + 4);
    A64Instruction? noInstruction = null;
    A64DecodeResult? noResult = null;
    Assert.That((first.Equals(same), first.Equals(other), first.Equals(noInstruction), first.GetHashCode() == same.GetHashCode()), Is.EqualTo((true, false, false, true)));
    Assert.That((first.ToString(), first.AliasMnemonic), Is.EqualTo(("nop", "nop")));
    var result = this._decoder.Decode(0xD503201Fu, At);
    Assert.That((result.Equals(this._decoder.Decode(0xD503201Fu, At)), result.Equals(noResult), result.GetHashCode() == this._decoder.Decode(0xD503201Fu, At).GetHashCode()),
      Is.EqualTo((true, false, true)));
  }

  [Test]
  public void TheGroupsComeFromTheBinarySpec() {
    Assert.That(A64Groups.Names, Is.EquivalentTo(new[] { "integer", "control", "hint", "flags", "memory", "crc", "float-simd", "atomic", "system" }));
    Assert.That((A64Groups.IsOpaque("integer"), A64Groups.IsOpaque("crc"), A64Groups.Of(A64Mnemonic.Opaque)), Is.EqualTo((false, true, (string?)null)));
    Assert.That(() => A64Groups.IsOpaque("vector"), Throws.ArgumentException);
    Assert.That(A64Groups.OpaqueText(0xFFFFFFFFu), Is.Null);
    Assert.That(A64Groups.OpaqueText(0x12137EDDu), Is.Null); // a reserved logical immediate AsmArm64 refuses only while formatting
    foreach (var mnemonic in Enum.GetValues<A64Mnemonic>().Where(mnemonic => mnemonic != A64Mnemonic.Opaque))
      Assert.That(A64Groups.Of(mnemonic), Is.Not.Null, mnemonic.ToString());
  }

  [Test]
  public void TheBitMaskDecoderFollowsThePseudoCode() {
    Assert.That((A64BitMasks.TryDecode(0, 0b111100, 0, 32, out var wmask, out var tmask), wmask, tmask), Is.EqualTo((true, 0x55555555UL, 0x55555555UL)));
    Assert.That(A64BitMasks.TryDecode(0, 0b111111, 0, 32, out _, out _), Is.False);
    Assert.That(A64BitMasks.TryDecode(0, 0b111110, 0, 32, out _, out _, immediate: false), Is.False); // a one-bit element
    Assert.That(A64BitMasks.TryDecode(1, 0b111111, 0, 64, out _, out _), Is.False);
    Assert.That(A64BitMasks.TryDecode(1, 0b000000, 0, 32, out _, out _), Is.False);
    Assert.That((A64BitMasks.TryDecode(1, 0b111111, 0, 64, out var all, out _, immediate: false), all), Is.EqualTo((true, ulong.MaxValue)));
    Assert.That((A64BitMasks.TryDecode(0, 0b000011, 0b000010, 32, out var rotated, out var top, immediate: false), rotated, top), Is.EqualTo((true, 0xC0000003UL, 0x3UL)));
  }

  [Test]
  public void TheFuzzTargetChecksTheDecoderContract() {
    var target = new A64DecodeFuzzTarget();
    Assert.That(target.Id, Is.EqualTo("a64-decode"));
    foreach (var input in (byte[][])[[], [0x1F], [0x1F, 0x20, 0x03, 0xD5], [0x00, 0x40, 0xC0, 0x1A], [0x00, 0x28, 0x21, 0x1E], [0xFF, 0xFF, 0xFF, 0xFF]])
      target.Execute(input);
    var nop = this.One(0xD503201Fu);
    byte[] bytes = [0x1F, 0x20, 0x03, 0xD5];
    Assert.Throws<ArgumentNullException>(() => A64DecodeFuzzTarget.Check(bytes, At, null!));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At + 4, new(nop, [])));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check([0x1F, 0x20], At, new(nop, [])));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check([0x00, 0x20, 0x03, 0xD5], At, new(nop, [])));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At, new(nop with { Alias = "" }, [])));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At, new(nop with { Alias = "nop " }, [])));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At, new(nop with { Group = "system" }, [])));
    var warning = this._decoder.Decode(0x1E212800u, At).Diagnostics;
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At, new(nop, warning)));
    var unallocated = this._decoder.Decode(0xFFFFFFFFu, At).Diagnostics;
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At, new(nop, unallocated)));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At, new(null, [])));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At, new(null, warning)));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check([0x1F], At, new(null, unallocated)));
    Assert.Throws<InvalidOperationException>(() => A64DecodeFuzzTarget.Check(bytes, At, new(null, this._decoder.Decode([0x1F], At).Diagnostics)));
  }

  private sealed class Buffer(ulong start, byte[] bytes) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= start && address - start < (ulong)bytes.Length ? bytes[(int)(address - start)] : null;

  }

}
