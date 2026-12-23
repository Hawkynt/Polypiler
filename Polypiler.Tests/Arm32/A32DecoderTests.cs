using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.Arm32.Decoding;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Fuzz;
using static Polypiler.Core.Frontends.Arm32.Decoding.ArmOperand;

namespace Polypiler.Tests.Arm32;

/// <summary>Checks the A32 decoder: text, operands, flow, groups and refusals (#920). Every expected text is what llvm-mc 23 prints.</summary>
[TestFixture]
public sealed class A32DecoderTests {

  private const ulong At = 0x8000;
  private readonly ArmDecoder _decoder = new();

  private static string Fixtures => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "arm32", "decode");

  private ArmInstruction One(uint word, ulong address = At, ArmFeatures features = ArmFeatures.Idiv) {
    var result = this._decoder.Decode(word, address, features);
    Assert.That(result.Diagnostics, Is.Empty, $"{word:X8}");
    return result.Instruction!;
  }

  private Diagnostic Refused(uint word, ArmFeatures features = ArmFeatures.Idiv) {
    var result = this._decoder.Decode(word, At, features);
    Assert.That(result.Instruction, Is.Null, $"{word:X8}");
    return result.Diagnostics.Single();
  }

  [Test]
  public void EveryRecordedFixtureWordHasTheLlvmTextFlowAndTarget() {
    using var recorded = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "a32.expected.json")));
    Assert.That(recorded.RootElement.GetArrayLength(), Is.EqualTo(1000));
    foreach (var row in recorded.RootElement.EnumerateArray()) {
      var word = row.GetProperty("word").GetString()!;
      var result = this._decoder.Decode(uint.Parse(word, NumberStyles.HexNumber, CultureInfo.InvariantCulture), row.GetProperty("address").GetUInt64(), ArmFeatures.Idiv);
      var instruction = result.Instruction!;
      Assert.That(result.Diagnostics.IsEmpty, Is.EqualTo(!ArmGroups.IsOpaque(instruction.Group)), word);
      if (!result.Diagnostics.IsEmpty)
        continue;
      var target = row.GetProperty("target");
      Assert.That((instruction.Text, instruction.Flow, instruction.Target), Is.EqualTo((
        row.GetProperty("text").GetString(),
        Enum.Parse<FlowKind>(row.GetProperty("flow").GetString()!),
        target.ValueKind == JsonValueKind.Null ? null : (ulong?)target.GetUInt64())), word);
    }
  }

  [Test]
  public void EveryRefusedFixtureWordHasItsDiagnostic() {
    foreach (var row in File.ReadAllLines(Path.Combine(Fixtures, "a32-invalid.hex.txt")).Where(line => !line.StartsWith('#'))) {
      var fields = row.Split('|', StringSplitOptions.TrimEntries);
      var word = uint.Parse(fields[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
      Assert.That(this.Refused(word, fields[1] == "idiv" ? ArmFeatures.Idiv : ArmFeatures.None).Code, Is.EqualTo(fields[2]), fields[0]);
    }
  }

  // Data processing in its operand forms and the aliases llvm-mc prints.
  [TestCase(0xE0800001u, "add r0, r0, r1", ArmMnemonic.Add)]
  [TestCase(0xE2810004u, "add r0, r1, #4", ArmMnemonic.Add)]
  [TestCase(0xE080000Du, "add r0, r0, sp", ArmMnemonic.Add)]
  [TestCase(0xE0900001u, "adds r0, r0, r1", ArmMnemonic.Add)]
  [TestCase(0x00900001u, "addseq r0, r0, r1", ArmMnemonic.Add)]
  [TestCase(0xE1800401u, "orr r0, r0, r1, lsl #8", ArmMnemonic.Orr)]
  [TestCase(0xE1800211u, "orr r0, r0, r1, lsl r2", ArmMnemonic.Orr)]
  [TestCase(0xE1800061u, "orr r0, r0, r1, rrx", ArmMnemonic.Orr)]
  [TestCase(0xE1800041u, "orr r0, r0, r1, asr #32", ArmMnemonic.Orr)]
  [TestCase(0xE1500001u, "cmp r0, r1", ArmMnemonic.Cmp)]
  [TestCase(0xE35000FFu, "cmp r0, #255", ArmMnemonic.Cmp)]
  [TestCase(0xE1100211u, "tst r0, r1, lsl r2", ArmMnemonic.Tst)]
  [TestCase(0xE1A00001u, "mov r0, r1", ArmMnemonic.Mov)]
  [TestCase(0xE1A00101u, "lsl r0, r1, #2", ArmMnemonic.Mov)]
  [TestCase(0xE1B000A1u, "lsrs r0, r1, #1", ArmMnemonic.Mov)]
  [TestCase(0xE1A00021u, "lsr r0, r1, #32", ArmMnemonic.Mov)]
  [TestCase(0xE1A00FE1u, "ror r0, r1, #31", ArmMnemonic.Mov)]
  [TestCase(0xE1A00061u, "rrx r0, r1", ArmMnemonic.Mov)]
  [TestCase(0xE1B00061u, "rrxs r0, r1", ArmMnemonic.Mov)]
  [TestCase(0xE1A00211u, "lsl r0, r1, r2", ArmMnemonic.Mov)]
  [TestCase(0xE1E00001u, "mvn r0, r1", ArmMnemonic.Mvn)]
  [TestCase(0xE1E00211u, "mvn r0, r1, lsl r2", ArmMnemonic.Mvn)]
  [TestCase(0xE3E00000u, "mvn r0, #0", ArmMnemonic.Mvn)]
  [TestCase(0xE3A00012u, "mov r0, #18", ArmMnemonic.Mov)]
  [TestCase(0xE3A00C01u, "mov r0, #256", ArmMnemonic.Mov)]
  [TestCase(0xE3A00FFFu, "mov r0, #1020", ArmMnemonic.Mov)]
  [TestCase(0xE3A004FFu, "mov r0, #-16777216", ArmMnemonic.Mov)]
  [TestCase(0xE3A0F4FFu, "mov pc, #4278190080", ArmMnemonic.Mov)]
  [TestCase(0xE3A00E01u, "mov r0, #1, #28", ArmMnemonic.Mov)]
  [TestCase(0xE3000000u, "movw r0, #0", ArmMnemonic.Movw)]
  [TestCase(0xE34F0FFFu, "movt r0, #65535", ArmMnemonic.Movt)]
  [TestCase(0xE320F000u, "nop", ArmMnemonic.Nop)]
  [TestCase(0x0320F000u, "nopeq", ArmMnemonic.Nop)]
  // Multiplies and divides.
  [TestCase(0xE0000291u, "mul r0, r1, r2", ArmMnemonic.Mul)]
  [TestCase(0xE0100291u, "muls r0, r1, r2", ArmMnemonic.Mul)]
  [TestCase(0xE0200291u, "mla r0, r1, r2, r0", ArmMnemonic.Mla)]
  [TestCase(0xE0600291u, "mls r0, r1, r2, r0", ArmMnemonic.Mls)]
  [TestCase(0xE0810392u, "umull r0, r1, r2, r3", ArmMnemonic.Umull)]
  [TestCase(0xE0A10392u, "umlal r0, r1, r2, r3", ArmMnemonic.Umlal)]
  [TestCase(0xE0C10392u, "smull r0, r1, r2, r3", ArmMnemonic.Smull)]
  [TestCase(0xE0E10392u, "smlal r0, r1, r2, r3", ArmMnemonic.Smlal)]
  [TestCase(0xE710F110u, "sdiv r0, r0, r1", ArmMnemonic.Sdiv)]
  [TestCase(0xE730F110u, "udiv r0, r0, r1", ArmMnemonic.Udiv)]
  // Loads and stores.
  [TestCase(0xE5910004u, "ldr r0, [r1, #4]", ArmMnemonic.Ldr)]
  [TestCase(0xE5910000u, "ldr r0, [r1]", ArmMnemonic.Ldr)]
  [TestCase(0xE5110000u, "ldr r0, [r1, #-0]", ArmMnemonic.Ldr)]
  [TestCase(0xE5B10000u, "ldr r0, [r1, #0]!", ArmMnemonic.Ldr)]
  [TestCase(0xE5310004u, "ldr r0, [r1, #-4]!", ArmMnemonic.Ldr)]
  [TestCase(0xE4910004u, "ldr r0, [r1], #4", ArmMnemonic.Ldr)]
  [TestCase(0xE4110004u, "ldr r0, [r1], #-4", ArmMnemonic.Ldr)]
  [TestCase(0xE7910002u, "ldr r0, [r1, r2]", ArmMnemonic.Ldr)]
  [TestCase(0xE7110002u, "ldr r0, [r1, -r2]", ArmMnemonic.Ldr)]
  [TestCase(0xE7B10002u, "ldr r0, [r1, r2]!", ArmMnemonic.Ldr)]
  [TestCase(0xE6910002u, "ldr r0, [r1], r2", ArmMnemonic.Ldr)]
  [TestCase(0xE7910102u, "ldr r0, [r1, r2, lsl #2]", ArmMnemonic.Ldr)]
  [TestCase(0xE7910062u, "ldr r0, [r1, r2, rrx]", ArmMnemonic.Ldr)]
  [TestCase(0xE6110062u, "ldr r0, [r1], -r2, rrx", ArmMnemonic.Ldr)]
  [TestCase(0xE59F0004u, "ldr r0, [pc, #4]", ArmMnemonic.Ldr)]
  [TestCase(0xE5810000u, "str r0, [r1]", ArmMnemonic.Str)]
  [TestCase(0xE52D0004u, "str r0, [sp, #-4]!", ArmMnemonic.Str)]
  [TestCase(0xE5D10000u, "ldrb r0, [r1]", ArmMnemonic.Ldrb)]
  [TestCase(0xE4D03001u, "ldrb r3, [r0], #1", ArmMnemonic.Ldrb)]
  [TestCase(0xE5C10000u, "strb r0, [r1]", ArmMnemonic.Strb)]
  [TestCase(0xE1D100B2u, "ldrh r0, [r1, #2]", ArmMnemonic.Ldrh)]
  [TestCase(0xE15100B2u, "ldrh r0, [r1, #-2]", ArmMnemonic.Ldrh)]
  [TestCase(0xE1F100B0u, "ldrh r0, [r1, #0]!", ArmMnemonic.Ldrh)]
  [TestCase(0xE05100B0u, "ldrh r0, [r1], #-0", ArmMnemonic.Ldrh)]
  [TestCase(0xE19100B2u, "ldrh r0, [r1, r2]", ArmMnemonic.Ldrh)]
  [TestCase(0xE01100B2u, "ldrh r0, [r1], -r2", ArmMnemonic.Ldrh)]
  [TestCase(0xE1C100B2u, "strh r0, [r1, #2]", ArmMnemonic.Strh)]
  [TestCase(0xE1D100D2u, "ldrsb r0, [r1, #2]", ArmMnemonic.Ldrsb)]
  [TestCase(0xE1D100F2u, "ldrsh r0, [r1, #2]", ArmMnemonic.Ldrsh)]
  [TestCase(0xE1C120D0u, "ldrd r2, r3, [r1]", ArmMnemonic.Ldrd)]
  [TestCase(0xE1E120D0u, "ldrd r2, r3, [r1, #0]!", ArmMnemonic.Ldrd)]
  [TestCase(0xE18120D4u, "ldrd r2, r3, [r1, r4]", ArmMnemonic.Ldrd)]
  [TestCase(0xE1C120F0u, "strd r2, r3, [r1]", ArmMnemonic.Strd)]
  [TestCase(0xE18120F2u, "strd r2, r3, [r1, r2]", ArmMnemonic.Strd)]
  // Load and store multiple.
  [TestCase(0xE8900006u, "ldm r0, {r1, r2}", ArmMnemonic.Ldm)]
  [TestCase(0xE8100006u, "ldmda r0, {r1, r2}", ArmMnemonic.Ldmda)]
  [TestCase(0xE9100006u, "ldmdb r0, {r1, r2}", ArmMnemonic.Ldmdb)]
  [TestCase(0xE9900006u, "ldmib r0, {r1, r2}", ArmMnemonic.Ldmib)]
  [TestCase(0xE8800006u, "stm r0, {r1, r2}", ArmMnemonic.Stm)]
  [TestCase(0xE8000006u, "stmda r0, {r1, r2}", ArmMnemonic.Stmda)]
  [TestCase(0xE9000006u, "stmdb r0, {r1, r2}", ArmMnemonic.Stmdb)]
  [TestCase(0xE9800006u, "stmib r0, {r1, r2}", ArmMnemonic.Stmib)]
  [TestCase(0xE8A10003u, "stm r1!, {r0, r1}", ArmMnemonic.Stm)]
  [TestCase(0xE8900001u, "ldm r0, {r0}", ArmMnemonic.Ldm)]
  [TestCase(0xE92D4010u, "push {r4, lr}", ArmMnemonic.Stmdb)]
  [TestCase(0xE8BD00F0u, "pop {r4, r5, r6, r7}", ArmMnemonic.Ldm)]
  [TestCase(0xE92D0010u, "stmdb sp!, {r4}", ArmMnemonic.Stmdb)]
  [TestCase(0xE8BD0010u, "ldm sp!, {r4}", ArmMnemonic.Ldm)]
  [TestCase(0xE9AD0003u, "stmib sp!, {r0, r1}", ArmMnemonic.Stmib)]
  // Reversal, extension and bit fields.
  [TestCase(0xE16F0F11u, "clz r0, r1", ArmMnemonic.Clz)]
  [TestCase(0xE6BF0F30u, "rev r0, r0", ArmMnemonic.Rev)]
  [TestCase(0xE6BF0FB1u, "rev16 r0, r1", ArmMnemonic.Rev16)]
  [TestCase(0xE6FF0F31u, "rbit r0, r1", ArmMnemonic.Rbit)]
  [TestCase(0xE6FF0FB1u, "revsh r0, r1", ArmMnemonic.Revsh)]
  [TestCase(0xE6AF0071u, "sxtb r0, r1", ArmMnemonic.Sxtb)]
  [TestCase(0xE6BF0471u, "sxth r0, r1, ror #8", ArmMnemonic.Sxth)]
  [TestCase(0xE6EF0C71u, "uxtb r0, r1, ror #24", ArmMnemonic.Uxtb)]
  [TestCase(0xE6FF0871u, "uxth r0, r1, ror #16", ArmMnemonic.Uxth)]
  [TestCase(0xE7E10050u, "ubfx r0, r0, #0, #2", ArmMnemonic.Ubfx)]
  [TestCase(0xE7A30250u, "sbfx r0, r0, #4, #4", ArmMnemonic.Sbfx)]
  [TestCase(0xE7C30010u, "bfi r0, r0, #0, #4", ArmMnemonic.Bfi)]
  [TestCase(0xE7DF001Fu, "bfc r0, #0, #32", ArmMnemonic.Bfc)]
  // Branches and traps.
  [TestCase(0xE12FFF1Eu, "bx lr", ArmMnemonic.Bx)]
  [TestCase(0xE12FFF31u, "blx r1", ArmMnemonic.Blx)]
  [TestCase(0xEF000000u, "svc #0", ArmMnemonic.Svc)]
  [TestCase(0x0F000001u, "svceq #1", ArmMnemonic.Svc)]
  [TestCase(0xEF123456u, "svc #1193046", ArmMnemonic.Svc)]
  [TestCase(0xE1212374u, "bkpt #4660", ArmMnemonic.Bkpt)]
  [TestCase(0xE7F000FFu, "udf #15", ArmMnemonic.Udf)]
  public void AWordDecodesToTheTextLlvmPrints(uint word, string text, ArmMnemonic mnemonic) {
    var instruction = this.One(word);
    Assert.That((instruction.ToString(), instruction.Mnemonic, instruction.Length, instruction.Encoding), Is.EqualTo((text, mnemonic, 4, word)));
    Assert.That(instruction.Name, Is.EqualTo(text.Split(' ')[0]));
    Assert.That(ArmGroups.IsOpaque(instruction.Group), Is.False);
  }

  // Test design row 2: the 16 opcodes in the four operand forms.
  [Test]
  public void EveryDataProcessingOpcodeDecodesInEveryOperandForm() {
    var names = new[] { "and", "eor", "sub", "rsb", "add", "adc", "sbc", "rsc", "tst", "teq", "cmp", "cmn", "orr", "mov", "bic", "mvn" };
    for (var opcode = 0u; opcode < 16; opcode++) {
      var compare = opcode is >= 8 and <= 11;
      var rn = opcode is 13 or 15 ? 0u : 1u;
      var word = 0xE0000000u | opcode << 21 | (compare ? 1u << 20 : 0) | rn << 16 | (compare ? 0 : 2u << 12);
      foreach (var form in new[] { word | 0x020000FFu, word | 3, word | 3 | 4 << 7 | 1 << 5, word | 3 | 4 << 8 | 1 << 4 | 2 << 5 }) {
        var instruction = this.One(form);
        Assert.That((instruction.Mnemonic.ToString().ToLowerInvariant(), instruction.SetFlags), Is.EqualTo((names[opcode], compare)), $"{form:X8}");
      }
    }
  }

  // Test design row 3.
  [Test]
  public void EveryConditionIsASuffix() {
    var suffixes = new[] { "eq", "ne", "hs", "lo", "mi", "pl", "vs", "vc", "hi", "ls", "ge", "lt", "gt", "le", "" };
    for (var condition = 0u; condition < 15; condition++) {
      var instruction = this.One(condition << 28 | 0x00800001u);
      Assert.That((instruction.Condition, instruction.Text), Is.EqualTo(((ArmCondition)condition, $"add{suffixes[condition]} r0, r0, r1")));
    }
  }

  [Test]
  public void OperandsCarryTheDecodedFields() {
    Assert.That(this.One(0xE3A00C01u).Operands, Is.EqualTo(new ArmOperand[] { new Register("r0"), new Immediate(256) }));
    Assert.That(this.One(0xE1A00021u).Operands[1], Is.EqualTo(new ShiftedRegister("r1", ArmShift.Lsr, 32, null)));
    Assert.That(this.One(0xE1A00061u).Operands[1], Is.EqualTo(new ShiftedRegister("r1", ArmShift.Rrx, null, null)));
    Assert.That(this.One(0xE1800211u).Operands[2], Is.EqualTo(new ShiftedRegister("r1", ArmShift.Lsl, null, "r2")));
    Assert.That(this.One(0xE5310004u).Operands[1], Is.EqualTo(new Memory("r1", new Immediate(4), false, true, true)));
    Assert.That(this.One(0xE6910002u).Operands[1], Is.EqualTo(new Memory("r1", new Register("r2"), true, false, false)));
    Assert.That(this.One(0xE92D4010u).Operands, Is.EqualTo(new ArmOperand[] { new Register("sp"), new RegisterList(["r4", "lr"]) }));
    Assert.That(this.One(0xE890FFFFu).Operands[1], Is.EqualTo(new RegisterList([.. Enumerable.Range(0, 13).Select(index => $"r{index}"), "sp", "lr", "pc"])));
    Assert.That(this.One(0xEAFFFFFEu).Operands.Single(), Is.EqualTo(new Label(At)));
    Assert.That(this.One(0xE7D00010u).Operands, Is.EqualTo(new ArmOperand[] { new Register("r0"), new Register("r0"), new Immediate(0), new Immediate(17) }));
    Assert.That(this.One(0xE0900001u).SetFlags, Is.True);
  }

  [Test]
  public void EveryOperandFormatsItself() {
    Assert.That(new Immediate(5).Format(), Is.EqualTo("#5"));
    Assert.That(new Label(0x8000).Format(), Is.EqualTo("0x8000"));
    Assert.That(new ShiftedRegister("r1", ArmShift.Ror, null, null).Format(), Is.EqualTo("r1, ror #0"));
    Assert.That(new Memory("r1", null, true, true, false).Format(), Is.EqualTo("[r1]"));
    Assert.That(new Memory("r1", null, true, true, true).Format(), Is.EqualTo("[r1, #0]!"));
    Assert.That(new Memory("r1", new ShiftedRegister("r2", ArmShift.Asr, 3, null), false, false, false).Format(), Is.EqualTo("[r1], -r2, asr #3"));
    var list = new RegisterList(["r0"]);
    Assert.That(list.GetHashCode(), Is.EqualTo(new RegisterList(["r0"]).GetHashCode()));
    Assert.That(new RegisterList(["r0"]).Equals(null), Is.False);
  }

  // Test design row 8, the flows and the targets, which wrap in the 32-bit address space.
  [TestCase(0xEA800000u, At, FlowKind.Jump, 0x1_0000_0000 + At + 8 - 0x2000000)]
  [TestCase(0xEA7FFFFFu, At, FlowKind.Jump, At + 8 + 0x1FFFFFC)]
  [TestCase(0x0AFFFFFEu, At, FlowKind.ConditionalJump, At)]
  [TestCase(0xEBFFFFFEu, At, FlowKind.Call, At)]
  [TestCase(0x0BFFFFFEu, At, FlowKind.Call, At)]
  [TestCase(0xFA000000u, At, FlowKind.Call, At + 8)]
  [TestCase(0xFBFFFFFFu, At, FlowKind.Call, At + 6)]
  [TestCase(0xEAFFFFFCu, 0ul, FlowKind.Jump, 0xFFFFFFF8ul)]
  public void ABranchTargetIncludesThePipelineOffset(uint word, ulong address, FlowKind flow, ulong target) {
    var instruction = this.One(word, address);
    Assert.That((instruction.Flow, instruction.Target), Is.EqualTo((flow, (ulong?)target)));
  }

  [TestCase(0xE12FFF1Eu, FlowKind.Return)]
  [TestCase(0xE12FFF11u, FlowKind.IndirectJump)]
  [TestCase(0x012FFF1Eu, FlowKind.ConditionalJump)]
  [TestCase(0xE12FFF31u, FlowKind.IndirectCall)]
  [TestCase(0xE1A0F00Eu, FlowKind.Return)]
  [TestCase(0xE1A0F001u, FlowKind.IndirectJump)]
  [TestCase(0x01A0F00Eu, FlowKind.ConditionalJump)]
  [TestCase(0xE3A0F4FFu, FlowKind.IndirectJump)]
  [TestCase(0xE49DF004u, FlowKind.Return)]
  [TestCase(0xE591F000u, FlowKind.IndirectJump)]
  [TestCase(0xE59FF000u, FlowKind.IndirectJump)]
  [TestCase(0xE49DF008u, FlowKind.IndirectJump)]
  [TestCase(0xE41DF004u, FlowKind.IndirectJump)]
  [TestCase(0xE59DF004u, FlowKind.IndirectJump)]
  [TestCase(0xE69DF001u, FlowKind.IndirectJump)]
  [TestCase(0xE8BD8010u, FlowKind.Return)]
  [TestCase(0xE8BD8000u, FlowKind.Return)]
  [TestCase(0xE89D8000u, FlowKind.IndirectJump)]
  [TestCase(0xE8908000u, FlowKind.IndirectJump)]
  [TestCase(0xE93D8000u, FlowKind.IndirectJump)]
  [TestCase(0x08BD8010u, FlowKind.ConditionalJump)]
  [TestCase(0xE92D8000u, FlowKind.Sequential)]
  [TestCase(0xEF000000u, FlowKind.Trap)]
  [TestCase(0xE1200070u, FlowKind.Trap)]
  [TestCase(0xE7F000F0u, FlowKind.Trap)]
  [TestCase(0xE0800001u, FlowKind.Sequential)]
  public void TheFlowFollowsTheInstruction(uint word, FlowKind flow) {
    var instruction = this.One(word);
    Assert.That((instruction.Flow, instruction.Target), Is.EqualTo((flow, (ulong?)null)));
  }

  // Test design row 5 and the other classes of the opaque groups.
  [TestCase(0xEE300A20u, "float-simd", FlowKind.Sequential)]
  [TestCase(0xEE000000u, "float-simd", FlowKind.Sequential)]
  [TestCase(0xF2000000u, "float-simd", FlowKind.Sequential)]
  [TestCase(0xF3000000u, "float-simd", FlowKind.Sequential)]
  [TestCase(0xF4000000u, "float-simd", FlowKind.Sequential)]
  [TestCase(0xFE000000u, "float-simd", FlowKind.Sequential)]
  [TestCase(0xFC400000u, "float-simd", FlowKind.Sequential)]
  [TestCase(0xFD000000u, "float-simd", FlowKind.Sequential)]
  [TestCase(0xE1910F9Fu, "atomic", FlowKind.Sequential)]
  [TestCase(0xF57FF01Fu, "atomic", FlowKind.Sequential)]
  [TestCase(0xE10F0000u, "system", FlowKind.Sequential)]
  [TestCase(0xE129F000u, "system", FlowKind.Sequential)]
  [TestCase(0xE320F001u, "system", FlowKind.Sequential)]
  [TestCase(0xE360F000u, "system", FlowKind.Sequential)]
  [TestCase(0xE321F000u, "system", FlowKind.Sequential)]
  [TestCase(0xE1B0F00Eu, "system", FlowKind.Return)]
  [TestCase(0xE25EF004u, "system", FlowKind.Return)]
  [TestCase(0xE12FFF21u, "system", FlowKind.Sequential)]
  [TestCase(0xE160006Eu, "system", FlowKind.Return)]
  [TestCase(0xE1400070u, "system", FlowKind.Trap)]
  [TestCase(0xE1600070u, "system", FlowKind.Trap)]
  [TestCase(0xE0F100B2u, "system", FlowKind.Sequential)]
  [TestCase(0xE4B10004u, "system", FlowKind.Sequential)]
  [TestCase(0xE8D00001u, "system", FlowKind.Sequential)]
  [TestCase(0xE8D08000u, "system", FlowKind.Return)]
  [TestCase(0xF1010000u, "system", FlowKind.Sequential)]
  [TestCase(0xF57FF04Fu, "system", FlowKind.Sequential)]
  [TestCase(0xF5D0F000u, "system", FlowKind.Sequential)]
  [TestCase(0xF6D0F000u, "system", FlowKind.Sequential)]
  [TestCase(0xF8100A00u, "system", FlowKind.Return)]
  [TestCase(0xF84D0500u, "system", FlowKind.Sequential)]
  [TestCase(0xE1000050u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE1000080u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE0400392u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE6110F10u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE6800010u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE6A00010u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE6A10071u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE68F0071u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE6C00070u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE6800FB0u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE6A00F30u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE7000010u, "dsp", FlowKind.Sequential)]
  [TestCase(0xE7800010u, "dsp", FlowKind.Sequential)]
  public void AnInstructionOfAnOpaqueGroupIsKeptWithAWarning(uint word, string group, FlowKind flow) {
    var result = this._decoder.Decode(word, At);
    var instruction = result.Instruction!;
    Assert.That((instruction.Group, instruction.Mnemonic, instruction.Flow, instruction.Text, instruction.Operands.Length),
      Is.EqualTo((group, ArmMnemonic.Opaque, flow, $".inst 0x{word:x8}", 0)));
    var warning = result.Diagnostics.Single();
    Assert.That((warning.Code, warning.Severity), Is.EqualTo(("PLY3802", DiagnosticSeverity.Warning)));
    Assert.That(warning.Message, Is.EqualTo($"'.inst 0x{word:x8}' at 0x8000 belongs to group '{group}', which is decoded but not lifted; it is kept as an opaque instruction"));
  }

  [TestCase(0xE1000010u)]
  [TestCase(0xE1000020u)]
  [TestCase(0xE1000030u)]
  [TestCase(0xE1000040u)]
  [TestCase(0xE1000060u)]
  [TestCase(0xE1000070u)]
  [TestCase(0xE3200000u)]
  [TestCase(0xE0500392u)]
  [TestCase(0xE0700291u)]
  [TestCase(0xEC000000u)]
  [TestCase(0x07F000F0u)]
  [TestCase(0xE6900F30u)]
  [TestCase(0xE6C00030u)]
  [TestCase(0xE7810030u)]
  [TestCase(0xF0000000u)]
  [TestCase(0xF0100000u)]
  [TestCase(0xF9000000u)]
  [TestCase(0xFC000000u)]
  [TestCase(0xFF000000u)]
  public void AnUndefinedWordIsRefused(uint word) {
    var diagnostic = this.Refused(word);
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3800", $"word 0x{word:X} at 0x8000 is not a defined A32 instruction")));
  }

  [TestCase(0xE00F0090u, "the PC as a multiply operand")]
  [TestCase(0xE0000F91u, "the PC as a multiply operand")]
  [TestCase(0xE0001291u, "Ra of MUL is not zero")]
  [TestCase(0xE020F291u, "the PC as a multiply operand")]
  [TestCase(0xE02F0291u, "the PC as a multiply operand")]
  [TestCase(0xE020029Fu, "the PC as a multiply operand")]
  [TestCase(0xE0200F91u, "the PC as a multiply operand")]
  [TestCase(0xE08F0392u, "the PC as a multiply operand")]
  [TestCase(0xE0811392u, "RdHi and RdLo are the same register")]
  [TestCase(0xE1101000u, "Rd of a compare is not zero")]
  [TestCase(0xE1A10001u, "Rn of a move is not zero")]
  [TestCase(0xE080008Du, "the SP or the PC as a shifted register")]
  [TestCase(0xE080008Fu, "the SP or the PC as a shifted register")]
  [TestCase(0xE1A0F211u, "the PC in a register-shifted register operand")]
  [TestCase(0xE08F0211u, "the PC in a register-shifted register operand")]
  [TestCase(0xE080021Fu, "the PC in a register-shifted register operand")]
  [TestCase(0xE0800F11u, "the PC in a register-shifted register operand")]
  [TestCase(0xE15F0211u, "the PC in a register-shifted register operand")]
  [TestCase(0xE1AF0211u, "Rn of a move is not zero")]
  [TestCase(0xE300F000u, "movw to the PC")]
  [TestCase(0xE340F000u, "movt to the PC")]
  [TestCase(0xE791000Fu, "the PC as the offset register")]
  [TestCase(0xE7BF0002u, "writeback to the PC")]
  [TestCase(0xE5BF0004u, "writeback to the PC")]
  [TestCase(0xE5D1F000u, "the PC as a byte transfer register")]
  [TestCase(0xE5B00004u, "writeback to the transfer register")]
  [TestCase(0xE19101B2u, "bits 11:8 of a register offset are not zero")]
  [TestCase(0xE19100BFu, "the PC as the offset register")]
  [TestCase(0xE1C110D0u, "Rt of a dual transfer is odd")]
  [TestCase(0xE1C1E0D0u, "the PC as the second transfer register")]
  [TestCase(0xE1E320D0u, "writeback to a transfer register or the PC")]
  [TestCase(0xE0CF20D0u, "writeback to a transfer register or the PC")]
  [TestCase(0xE1E220D0u, "writeback to a transfer register or the PC")]
  [TestCase(0xE18120D2u, "the offset register is loaded")]
  [TestCase(0xE18120D3u, "the offset register is loaded")]
  [TestCase(0xE1D1F0B2u, "the PC as a halfword or byte transfer register")]
  [TestCase(0xE1FF00B2u, "writeback to the transfer register or the PC")]
  [TestCase(0xE1F000B2u, "writeback to the transfer register or the PC")]
  [TestCase(0xE8BD0000u, "an empty register list")]
  [TestCase(0xE89F0001u, "the PC as the base register")]
  [TestCase(0xE8B10003u, "a loaded base register with writeback")]
  [TestCase(0xE12FF31Eu, "bits 19:8 of BX are not all ones")]
  [TestCase(0xE16E0F11u, "bits 19:16 and 11:8 of CLZ are not all ones")]
  [TestCase(0xE16F0E11u, "bits 19:16 and 11:8 of CLZ are not all ones")]
  [TestCase(0xE16FFF11u, "the PC as a CLZ operand")]
  [TestCase(0xE16F0F1Fu, "the PC as a CLZ operand")]
  [TestCase(0xE12FF331u, "bits 19:8 of BLX are not all ones")]
  [TestCase(0xE12FFF3Fu, "BLX to the PC")]
  [TestCase(0x01200070u, "a conditional BKPT")]
  [TestCase(0xE6B00F30u, "bits 19:16 and 11:8 of a reversal are not all ones")]
  [TestCase(0xE6BF0E30u, "bits 19:16 and 11:8 of a reversal are not all ones")]
  [TestCase(0xE6BFFF30u, "the PC as a reversal operand")]
  [TestCase(0xE6BF0F3Fu, "the PC as a reversal operand")]
  [TestCase(0xE6EF0271u, "bits 9:8 of an extension are not zero")]
  [TestCase(0xE6EFF071u, "the PC as an extension operand")]
  [TestCase(0xE6EF007Fu, "the PC as an extension operand")]
  [TestCase(0xE7E1005Fu, "the PC as a bit-field operand")]
  [TestCase(0xE7E1F050u, "the PC as a bit-field operand")]
  [TestCase(0xE7FF0FD0u, "the field ends above bit 31")]
  [TestCase(0xE7CEF71Fu, "the PC as a bit-field operand")]
  [TestCase(0xE7C30211u, "the msb is below the lsb")]
  [TestCase(0xE7100110u, "bits 15:12 of a divide are not all ones")]
  [TestCase(0xE71FF110u, "the PC as a divide operand")]
  [TestCase(0xE710FF10u, "the PC as a divide operand")]
  [TestCase(0xE710F11Fu, "the PC as a divide operand")]
  public void AnUnpredictableWordIsRefused(uint word, string reason) {
    var diagnostic = this.Refused(word);
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3803", $"word 0x{word:X} at 0x8000 is UNPREDICTABLE ({reason})")));
  }

  // Arm ARM A5.4.3, every op1 and op2 with A = 1111 and A = 0000: the lifted encodings, the DSP group and UNDEFINED.
  [Test]
  public void ThePackingAndReversalTableIsDecodedCellByCell() {
    var lifted = new Dictionary<(uint, uint, bool), string> {
      [(0b011, 0b001, true)] = "rev", [(0b011, 0b101, true)] = "rev16", [(0b111, 0b001, true)] = "rbit", [(0b111, 0b101, true)] = "revsh",
      [(0b010, 0b011, true)] = "sxtb", [(0b011, 0b011, true)] = "sxth", [(0b110, 0b011, true)] = "uxtb", [(0b111, 0b011, true)] = "uxth"
    };
    for (var op1 = 0u; op1 < 8; op1++)
      for (var op2 = 0u; op2 < 8; op2++)
        foreach (var all in new[] { true, false }) {
          var word = 0xE6800010u | op1 << 20 | (all ? 0xFu : 0) << 16 | (op2 == 0b011 ? 0u : 0xF00u) | op2 << 5 | 1;
          var result = this._decoder.Decode(word, At);
          var dsp = (op2 & 1) == 0 && op1 is 0b000 or 0b010 or 0b011 or 0b110 or 0b111
            || op2 == 0b011 && op1 is not (0b001 or 0b101) && !lifted.ContainsKey((op1, op2, all))
            || (op1, op2) is (0b000, 0b101) or (0b010, 0b001) or (0b110, 0b001);
          var expected = lifted.TryGetValue((op1, op2, all), out var name) ? name
            : dsp ? "dsp"
            : (op1, op2) is (0b011, 0b001) or (0b011, 0b101) or (0b111, 0b001) or (0b111, 0b101) ? "PLY3803"
            : "PLY3800";
          var actual = result.Instruction switch {
            { Mnemonic: ArmMnemonic.Opaque } opaque => opaque.Group,
            { } instruction => instruction.Name,
            null => result.Diagnostics.Single().Code
          };
          Assert.That(actual, Is.EqualTo(expected), $"{word:X8}");
        }
  }

  [Test]
  public void ADivideNeedsTheIdivFeature() {
    var diagnostic = this.Refused(0xE710F110u, ArmFeatures.None);
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3805", "'sdiv' at 0x8000 requires CPU feature 'idiv'")));
    Assert.That(this.One(0xE710F110u).Group, Is.EqualTo("divide"));
  }

  // Test design rows 12 and 13.
  [Test]
  public void BytesAreDecodedInArmStateLittleEndianOnly() {
    byte[] bytes = [0x01, 0x00, 0x80, 0xE0];
    Assert.That(this._decoder.Decode(bytes, At, ArmMode.Arm).Instruction!.Text, Is.EqualTo("add r0, r0, r1"));
    Assert.That(this._decoder.Decode(bytes, At, ArmMode.Arm, ByteOrder.Little, ArmFeatures.Idiv).Instruction!.Text, Is.EqualTo("add r0, r0, r1"));
    Assert.That(Message(this._decoder.Decode(bytes, At, ArmMode.Thumb)), Is.EqualTo("PLY3804 mode 'thumb' or byte order 'little' is not supported for ISA 'arm32'"));
    Assert.That(Message(this._decoder.Decode(bytes, At, ArmMode.Arm, ByteOrder.Big)), Is.EqualTo("PLY3804 mode 'arm' or byte order 'big' is not supported for ISA 'arm32'"));
    Assert.That(Message(this._decoder.Decode(bytes, 0x8002, ArmMode.Arm)), Is.EqualTo("PLY3801 address 0x8002 is not aligned to 4 for mode arm"));
    Assert.That(Message(this._decoder.Decode(bytes[..3], At, ArmMode.Arm)), Is.EqualTo("PLY3801 instruction at 0x8000 is truncated (3 of 4 byte(s))"));
    Assert.That(Message(this._decoder.Decode([], At, ArmMode.Arm)), Is.EqualTo("PLY3801 instruction at 0x8000 is truncated (0 of 4 byte(s))"));
    Assert.Throws<ArgumentException>(() => this._decoder.Decode(0xE0800001u, 0x8002));
    Assert.That(this._decoder.Isa, Is.EqualTo("arm32"));
  }

  private static string Message(ArmDecodeResult result) {
    Assert.That(result.Instruction, Is.Null);
    return $"{result.Diagnostics.Single().Code} {result.Diagnostics.Single().Message}";
  }

  [Test]
  public void TheDisassemblerPortReadsBytesAndReportsDiagnostics() {
    var memory = new Dictionary<ulong, byte> { [0x8000] = 0xFE, [0x8001] = 0xFF, [0x8002] = 0xFF, [0x8003] = 0xEB, [0x8004] = 0x20, [0x8005] = 0x0A, [0x8006] = 0x30, [0x8007] = 0xEE, [0x8008] = 0x00 };
    var source = new Bytes(memory);
    var sink = new Sink();
    var call = this._decoder.Disassemble(source, 0x8000, ArmDecoder.ArmModeName, sink)!;
    Assert.That((call.Address, call.Length, call.Flow, call.Targets.Single(), call.Returns, call.Text), Is.EqualTo((0x8000ul, 4, FlowKind.Call, 0x8000ul, true, "bl #-8")));
    Assert.That(call.Payload, Is.InstanceOf<ArmInstruction>());
    var opaque = this._decoder.Disassemble(source, 0x8004, ArmDecoder.ArmModeName, sink)!;
    Assert.That((opaque.Targets.IsEmpty, opaque.Returns, sink.Codes.Single()), Is.EqualTo((true, false, "PLY3802")));
    Assert.That(this._decoder.Disassemble(source, 0x8008, ArmDecoder.ArmModeName, sink), Is.Null);
    Assert.That(this._decoder.Disassemble(source, 0x8000, ArmDecoder.ThumbModeName, sink), Is.Null);
    Assert.That(this._decoder.Disassemble(new Bytes(null), ulong.MaxValue, ArmDecoder.ArmModeName, sink), Is.Null);
    Assert.That(sink.Codes, Is.EqualTo(new[] { "PLY3802", "PLY3801", "PLY3804", "PLY3801" }));
    Assert.Throws<ArgumentNullException>(() => this._decoder.Disassemble(null!, 0, "arm", sink));
    Assert.Throws<ArgumentNullException>(() => this._decoder.Disassemble(source, 0, null!, sink));
    Assert.Throws<ArgumentNullException>(() => this._decoder.Disassemble(source, 0, "arm", null!));
  }

  [Test]
  public void TheGroupTableNamesEveryMnemonic() {
    Assert.That(ArmGroups.Names, Is.EqualTo(new[] { "integer", "divide", "memory", "control", "trap", "hint", "float-simd", "atomic", "system", "dsp" }));
    foreach (var mnemonic in Enum.GetValues<ArmMnemonic>().Where(mnemonic => mnemonic != ArmMnemonic.Opaque))
      Assert.That(ArmGroups.Of(mnemonic), Is.Not.Null, mnemonic.ToString());
    Assert.That(ArmGroups.Of(ArmMnemonic.Opaque), Is.Null);
    Assert.That(ArmGroups.IsOpaque("dsp"), Is.True);
    Assert.Throws<ArgumentException>(() => ArmGroups.IsOpaque("nothing"));
  }

  [Test]
  public void RecordsCompareByValue() {
    var instruction = this.One(0xE92D4010u);
    var again = this.One(0xE92D4010u);
    Assert.That((instruction, instruction.GetHashCode()), Is.EqualTo((again, again.GetHashCode())));
    Assert.That(instruction.Equals(null), Is.False);
    Assert.That(instruction, Is.Not.EqualTo(again with { Text = "x" }));
    Assert.That(instruction, Is.Not.EqualTo(again with { Name = "x" }));
    Assert.That(instruction, Is.Not.EqualTo(again with { Operands = [] }));
    var result = this._decoder.Decode(0xE92D4010u, At);
    var same = this._decoder.Decode(0xE92D4010u, At);
    Assert.That((result, result.GetHashCode()), Is.EqualTo((same, same.GetHashCode())));
    Assert.That(result, Is.Not.EqualTo(new ArmDecodeResult(null, result.Diagnostics)));
    Assert.That(same.Equals(null), Is.False);
  }

  [Test]
  public void TheFuzzTargetHoldsTheDecoderToItsContract() {
    var target = new A32DecodeFuzzTarget();
    Assert.That(target.Id, Is.EqualTo("a32-decode"));
    foreach (var input in new byte[][] { [], [0x01, 0x00, 0x80], [0x01, 0x00, 0x80, 0xE0], [0x20, 0x0A, 0x30, 0xEE], [0x10, 0xF1, 0x10, 0xE7], [0x10, 0x00, 0x00, 0xE1], [0x90, 0x00, 0x0F, 0xE0] })
      Assert.DoesNotThrow(() => target.Execute(input));
    var add = this.One(0xE0800001u, 0xFFFF_FFFC);
    var opaque = this._decoder.Decode(0xEE300A20u, 0xFFFF_FFFC);
    byte[] word = [0x01, 0x00, 0x80, 0xE0];
    var warning = opaque.Diagnostics.Single();
    var error = this.Refused(0xE1000010u);
    Assert.Throws<ArgumentNullException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, null!));
    Assert.DoesNotThrow(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word[..3], 0xFFFF_FFFC, new(add, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0x8000, new(add, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add with { Length = 2 }, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add with { Encoding = 0 }, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add with { Text = "" }, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add with { Text = " add" }, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add with { Target = 0x1_0000_0000 }, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add with { Mnemonic = ArmMnemonic.Opaque }, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add, [warning])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(add, [error])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check([0x20, 0x0A, 0x30, 0xEE], 0xFFFF_FFFC, opaque with { Diagnostics = [] }));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(null, [])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(null, [error, error])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, new(null, [warning])));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word, 0xFFFF_FFFC, this._decoder.Decode(word[..3], 0x8000, ArmMode.Arm)));
    Assert.Throws<InvalidOperationException>(() => A32DecodeFuzzTarget.Check(word[..3], 0xFFFF_FFFC, new(null, [error])));
  }

  private sealed class Bytes(Dictionary<ulong, byte>? memory) : IMachineCodeSource {

    public byte? ByteAt(ulong address) {
      if (memory is null)
        return 0;
      return memory.TryGetValue(address, out var value) ? value : null;
    }

  }

  private sealed class Sink : IDiagnosticSink {

    public List<string> Codes { get; } = [];

    public void Report(Diagnostic diagnostic) => this.Codes.Add(diagnostic.Code);

  }

}
