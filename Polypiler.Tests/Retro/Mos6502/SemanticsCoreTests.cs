using System;
using System.Collections.Immutable;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Interpreter;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Tests.MachineSemantics.Support;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>
/// The hand-computed cases of #1027's test design for <see cref="Mos6502Semantics"/>: one per row of the
/// coverage table, the addressing modes, the branches, the boundaries of page zero, the stack page and the
/// address space, and the refusals. Each case is derived from the MCS6500 Microcomputer Family Programming
/// Manual (1976); the instruction runs at <c>0xC000</c> through <see cref="Mos6502Stepper"/>.
/// </summary>
[TestFixture]
public sealed class SemanticsCoreTests {

  private const ushort Origin = 0xC000;

  private static MachineState At(string hex, byte s = 0xFF, byte a = 0, byte x = 0, byte y = 0, byte p = 0x20)
    => Mos6502Stepper.State(Origin, s, a, x, y, p).Bytes(Origin, hex);

  private static byte Reg(MachineState state, string register) => (byte)state.Register(register)!.Value;

  private static ushort Pc(MachineState state) => (ushort)state.Register("PC")!.Value;

  private static string Flags(MachineState state) => string.Concat(new[] { "N", "V", "D", "I", "Z", "C" }.Select(flag => state.Flag(flag) == true ? flag : "-"));

  private static MachineFragment Fragment(string hex, ushort address = Origin) {
    var sink = new DiagnosticBag();
    var (_, fragment) = Mos6502Stepper.Expand(Mos6502Stepper.State(address).Bytes(address, hex), address, sink);
    Assert.That(sink.Items, Is.Empty);
    return fragment;
  }

  /// <summary>Test design 1: loads set N and Z from the value; stores set nothing.</summary>
  [TestCase("A9 00", "A", 0x00, "----Z-")]
  [TestCase("A2 80", "X", 0x80, "N-----")]
  [TestCase("A0 7F", "Y", 0x7F, "------")]
  public void Loads_SetTheRegisterAndNZ(string hex, string register, int value, string flags) {
    var state = At(hex, p: 0x20);
    Mos6502Stepper.Step(state);
    Assert.That((Reg(state, register), Flags(state), Pc(state)), Is.EqualTo(((byte)value, flags, (ushort)(Origin + 2))));
  }

  /// <summary>Test design 1: STA, STX, STY store the register and change no flag.</summary>
  [TestCase("85 10", 0x0010)]
  [TestCase("86 11", 0x0011)]
  [TestCase("84 12", 0x0012)]
  public void Stores_WriteTheRegisterAndNoFlag(string hex, int address) {
    var state = At(hex, a: 0x11, x: 0x22, y: 0x33, p: 0xFF);
    var step = Mos6502Stepper.Step(state);
    Assert.That(state.Memory.Read((ulong)address), Is.EqualTo((byte)(0x11 * (address - 0x0F))));
    Assert.That(step.Fragment.Instructions.Any(each => each.Opcode == MachineOpcode.FlagWrite), Is.False);
    Assert.That(Flags(state), Is.EqualTo("NVDIZC"));
  }

  /// <summary>Test design 1: transfers copy and set N and Z, except TXS; V stays set.</summary>
  [TestCase("AA", "X", "NV----")]
  [TestCase("A8", "Y", "NV----")]
  [TestCase("8A", "A", "-V--Z-")]
  [TestCase("98", "A", "-V----")]
  [TestCase("BA", "X", "-V----")]
  [TestCase("9A", "SP", "-V----")]
  public void Transfers_CopyTheRegister(string hex, string target, string flags) {
    var state = At(hex, s: 0x40, a: 0x90, x: 0x00, y: 0x05, p: 0x60);
    Mos6502Stepper.Step(state);
    var expected = hex switch { "AA" or "A8" => 0x90, "8A" or "9A" => 0x00, "98" => 0x05, _ => 0x40 };
    Assert.That((Reg(state, target), Flags(state)), Is.EqualTo(((byte)expected, flags)));
  }

  /// <summary>Test design 1: AND, ORA and EOR combine with A and set N and Z.</summary>
  [TestCase("29 F0", 0x0C, 0x00, "----Z-")]
  [TestCase("09 80", 0x0C, 0x8C, "N-----")]
  [TestCase("49 FF", 0xF3, 0x0C, "------")]
  public void Logic_CombinesWithA(string hex, int a, int expected, string flags) {
    var state = At(hex, a: (byte)a);
    Mos6502Stepper.Step(state);
    Assert.That((Reg(state, "A"), Flags(state)), Is.EqualTo(((byte)expected, flags)));
  }

  /// <summary>Test design 13: BIT takes Z from A AND m, N and V from bits 7 and 6 of m, and leaves A.</summary>
  [Test]
  public void Bit_TestsWithoutChangingA() {
    var state = At("24 10", a: 0x01).Bytes(0x0010, "C0");
    Mos6502Stepper.Step(state);
    Assert.That((Reg(state, "A"), Flags(state)), Is.EqualTo(((byte)0x01, "NV--Z-")));
  }

  /// <summary>Test design 1: shifts of the accumulator, as the feature's outline.</summary>
  [TestCase("0A", 0x81, false, 0x02, "-----C")]
  [TestCase("4A", 0x01, false, 0x00, "----ZC")]
  [TestCase("2A", 0x80, true, 0x01, "-----C")]
  [TestCase("6A", 0x01, true, 0x80, "N----C")]
  [TestCase("2A", 0x40, false, 0x80, "N-----")]
  [TestCase("6A", 0x02, false, 0x01, "------")]
  public void Shifts_MoveTheOutgoingBitIntoCarry(string hex, int a, bool carry, int result, string flags) {
    var state = At(hex, a: (byte)a, p: (byte)(0x20 | (carry ? 1 : 0)));
    Mos6502Stepper.Step(state);
    Assert.That((Reg(state, "A"), Flags(state)), Is.EqualTo(((byte)result, flags)));
  }

  /// <summary>The shape #1027 gives for <c>ASL $10</c>: load, carry, shift, store, then C, N and Z each on its own.</summary>
  [Test]
  public void AslZeroPage_HasTheSpecifiedShape() {
    var fragment = Fragment("06 10");
    Assert.That(fragment.Instructions.Select(each => each.Opcode), Is.EqualTo(new[] {
      MachineOpcode.Load, MachineOpcode.ULe, MachineOpcode.Shl, MachineOpcode.Store, MachineOpcode.FlagWrite,
      MachineOpcode.ULe, MachineOpcode.FlagWrite, MachineOpcode.Eq, MachineOpcode.FlagWrite
    }));
    Assert.That(fragment.Instructions.Where(each => each.Opcode == MachineOpcode.FlagWrite).Select(each => each.Storage), Is.EqualTo(new[] { "C", "N", "Z" }));
    Assert.That(fragment.Instructions[0].Operands[0], Is.EqualTo(new MachineImmediate(0x10)));
    Assert.That(fragment.Instructions.Select(each => each.Origin), Has.All.EqualTo(new MachineOrigin("mos6502", "nmos", Origin, [0x06, 0x10], "ASL $10")));
    Assert.That((fragment.Flow, fragment.Targets), Is.EqualTo((FlowKind.Sequential, ImmutableArray<ulong>.Empty)).Using<(FlowKind, ImmutableArray<ulong>)>((x, y) => x.Item1 == y.Item1 && x.Item2.SequenceEqual(y.Item2)));
  }

  /// <summary>Shifts in memory store the result and leave A alone.</summary>
  [TestCase("1E 00 20", 0x2001, 0x81, 0x02, "-----C")]
  [TestCase("46 10", 0x0010, 0x01, 0x00, "----ZC")]
  [TestCase("2E 00 20", 0x2000, 0x80, 0x00, "----ZC")]
  [TestCase("76 0F", 0x0010, 0x02, 0x01, "------")]
  public void ShiftsInMemory_StoreTheResult(string hex, int address, int value, int result, string flags) {
    var state = At(hex, a: 0x55, x: 1).Bytes((ushort)address, value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
    Mos6502Stepper.Step(state);
    Assert.That((state.Memory.Read((ulong)address), Reg(state, "A"), Flags(state)), Is.EqualTo(((byte?)result, (byte)0x55, flags)));
  }

  /// <summary>Test design 11 and the INC/DEC rows: wrap modulo 256; C and V unchanged.</summary>
  [TestCase("E8", "X", 0xFF, 0x00, "-V--ZC")]
  [TestCase("CA", "X", 0x00, 0xFF, "NV---C")]
  [TestCase("C8", "Y", 0x7F, 0x80, "NV---C")]
  [TestCase("88", "Y", 0x01, 0x00, "-V--ZC")]
  public void Counting_WrapsAndKeepsCarryAndOverflow(string hex, string register, int before, int after, string flags) {
    var state = At(hex, x: (byte)before, y: (byte)before, p: 0x61);
    Mos6502Stepper.Step(state);
    Assert.That((Reg(state, register), Flags(state)), Is.EqualTo(((byte)after, flags)));
  }

  /// <summary>INC and DEC of memory.</summary>
  [TestCase("E6 10", 0xFF, 0x00, "----Z-")]
  [TestCase("CE 00 20", 0x00, 0xFF, "N-----")]
  public void CountingMemory_Wraps(string hex, int before, int after, string flags) {
    var address = hex.Length > 5 ? 0x2000UL : 0x10UL;
    var state = At(hex);
    state.Memory.Write(address, (byte)before);
    Mos6502Stepper.Step(state);
    Assert.That((state.Memory.Read(address), Flags(state)), Is.EqualTo(((byte?)after, flags)));
  }

  /// <summary>Test design 12: CMP against equal, greater and smaller operands.</summary>
  [TestCase(0x40, "----ZC")]
  [TestCase(0x41, "N-----")]
  [TestCase(0x3F, "-----C")]
  public void Compare_SetsCarryZeroAndNegative(int operand, string flags) {
    var state = At("C9 " + operand.ToString("X2", System.Globalization.CultureInfo.InvariantCulture), a: 0x40);
    Mos6502Stepper.Step(state);
    Assert.That((Reg(state, "A"), Flags(state)), Is.EqualTo(((byte)0x40, flags)));
  }

  /// <summary>CPX and CPY compare their register.</summary>
  [TestCase("E0 10", "----ZC")]
  [TestCase("C0 10", "N-----")]
  public void CompareIndex_UsesItsRegister(string hex, string flags) {
    var state = At(hex, x: 0x10, y: 0x0F);
    Mos6502Stepper.Step(state);
    Assert.That(Flags(state), Is.EqualTo(flags));
  }

  /// <summary>Test design 1: each flag instruction sets exactly its flag.</summary>
  [TestCase("18", 0xFF, "NVDIZ-")]
  [TestCase("38", 0x20, "-----C")]
  [TestCase("58", 0xFF, "NVD-ZC")]
  [TestCase("78", 0x20, "---I--")]
  [TestCase("B8", 0xFF, "N-DIZC")]
  [TestCase("D8", 0xFF, "NV-IZC")]
  [TestCase("F8", 0x20, "--D---")]
  public void FlagInstructions_SetOneFlag(string hex, int p, string flags) {
    var state = At(hex, p: (byte)p);
    var step = Mos6502Stepper.Step(state);
    Assert.That(Flags(state), Is.EqualTo(flags));
    Assert.That(step.Fragment.Instructions, Has.Length.EqualTo(1));
  }

  /// <summary>Test design 3: LDA reads from the address each of its eight modes computes.</summary>
  [TestCase("A9 42", null)]
  [TestCase("A5 30", 0x0030)]
  [TestCase("B5 30", 0x0032)]
  [TestCase("AD 34 12", 0x1234)]
  [TestCase("BD 34 12", 0x1236)]
  [TestCase("B9 34 12", 0x1237)]
  [TestCase("A1 30", 0x2010)]
  [TestCase("B1 40", 0x3003)]
  public void LdaModes_ReadTheComputedAddress(string hex, int? address) {
    var state = At(hex, x: 2, y: 3).Bytes(0x0032, "10 20").Bytes(0x0040, "00 30");
    if (address is { } at)
      state.Memory.Write((ulong)at, 0x42);
    Mos6502Stepper.Step(state);
    Assert.That(Reg(state, "A"), Is.EqualTo(0x42));
  }

  /// <summary>LDX zp,Y and STX zp,Y index with Y.</summary>
  [Test]
  public void ZeroPageY_IndexesWithY() {
    var state = At("B6 F0", y: 0x20).Bytes(0x0010, "99");
    Mos6502Stepper.Step(state);
    Assert.That(Reg(state, "X"), Is.EqualTo(0x99));
  }

  /// <summary>The feature's case: indexed page-zero addressing wraps inside page zero.</summary>
  [Test]
  public void ZeroPageX_WrapsInsidePageZero() {
    var state = At("B5 FF", x: 0x02).Bytes(0x0001, "5A").Bytes(0x0101, "A5");
    Mos6502Stepper.Step(state);
    Assert.That(Reg(state, "A"), Is.EqualTo(0x5A));
  }

  /// <summary>Test design 8: the pointer of (zp),Y at $FF takes its high byte from $00.</summary>
  [Test]
  public void IndirectIndexedY_PointerAtFF_WrapsTo00() {
    var state = At("B1 FF", y: 1).Bytes(0x00FF, "00").Bytes(0x0000, "20").Bytes(0x2001, "77").Bytes(0x0100, "EE");
    Mos6502Stepper.Step(state);
    Assert.That(Reg(state, "A"), Is.EqualTo(0x77));
  }

  /// <summary>Test design 9: the pointer of (zp,X) at $FF takes its high byte from $00.</summary>
  [Test]
  public void IndexedIndirectX_PointerAtFF_WrapsTo00() {
    var state = At("A1 FF").Bytes(0x00FF, "34").Bytes(0x0000, "12").Bytes(0x1234, "66").Bytes(0x0100, "EE");
    Mos6502Stepper.Step(state);
    Assert.That(Reg(state, "A"), Is.EqualTo(0x66));
  }

  /// <summary>Test design 10: absolute,X wraps at the end of the address space.</summary>
  [Test]
  public void AbsoluteX_AcrossFFFF_WrapsTo0000() {
    var state = At("BD FF FF", x: 1).Bytes(0x0000, "3C");
    Mos6502Stepper.Step(state);
    Assert.That(Reg(state, "A"), Is.EqualTo(0x3C));
  }

  /// <summary>Test design 4: each branch, taken and not taken.</summary>
  [TestCase("10", 0x00, true)]
  [TestCase("10", 0x80, false)]
  [TestCase("30", 0x80, true)]
  [TestCase("30", 0x00, false)]
  [TestCase("50", 0x00, true)]
  [TestCase("50", 0x40, false)]
  [TestCase("70", 0x40, true)]
  [TestCase("70", 0x00, false)]
  [TestCase("90", 0x00, true)]
  [TestCase("90", 0x01, false)]
  [TestCase("B0", 0x01, true)]
  [TestCase("B0", 0x00, false)]
  [TestCase("D0", 0x00, true)]
  [TestCase("D0", 0x02, false)]
  [TestCase("F0", 0x02, true)]
  [TestCase("F0", 0x00, false)]
  public void Branches_GoToTheTargetOnlyWhenTheFlagHasTheTestedValue(string opcode, int p, bool taken) {
    var state = At(opcode + " 10", p: (byte)(0x20 | p));
    var step = Mos6502Stepper.Step(state);
    Assert.That(Pc(state), Is.EqualTo(taken ? 0xC012 : 0xC002));
    Assert.That((step.Fragment.Flow, step.Fragment.Targets.Single()), Is.EqualTo((FlowKind.ConditionalJump, 0xC012UL)));
    Assert.That(step.Fragment.Instructions[^1].Type, Is.EqualTo(MachineType.Bool));
  }

  /// <summary>JMP absolute has no operations; its target is the fragment's.</summary>
  [Test]
  public void JmpAbsolute_OnlyTransfersControl() {
    var state = At("4C 34 12");
    var step = Mos6502Stepper.Step(state);
    Assert.That((step.Fragment.Instructions.Length, Pc(state)), Is.EqualTo((0, (ushort)0x1234)));
  }

  /// <summary>The feature's case: the NMOS indirect jump takes the high byte from the start of the pointer's page.</summary>
  [Test]
  public void JmpIndirect_DoesNotCarryIntoThePointersHighByte() {
    var state = At("6C FF 10").Bytes(0x10FF, "34").Bytes(0x1000, "12").Bytes(0x1100, "56");
    var step = Mos6502Stepper.Step(state);
    Assert.That((Pc(state), step.Fragment.Flow), Is.EqualTo(((ushort)0x1234, FlowKind.IndirectJump)));
  }

  /// <summary>The feature's case: JSR pushes the address of its last byte, high first, and RTS returns behind it.</summary>
  [Test]
  public void JsrThenRts_ReturnsBehindTheCall() {
    var state = Mos6502Stepper.State(Origin).Bytes(Origin, "20 10 C0").Bytes(0xC010, "60");
    Mos6502Stepper.Step(state);
    Assert.That((Pc(state), Reg(state, "SP"), state.Memory.Read(0x01FF), state.Memory.Read(0x01FE)), Is.EqualTo(((ushort)0xC010, (byte)0xFD, (byte?)0xC0, (byte?)0x02)));
    Mos6502Stepper.Step(state);
    Assert.That((Pc(state), Reg(state, "SP")), Is.EqualTo(((ushort)0xC003, (byte)0xFF)));
  }

  /// <summary>The feature's case: PHP pushes bit 5 and the break bit set.</summary>
  [Test]
  public void Php_PushesTheBreakBitAndBit5() {
    var state = At("08", p: 0x07);
    Mos6502Stepper.Step(state);
    Assert.That((state.Memory.Read(0x01FF), Reg(state, "SP")), Is.EqualTo(((byte?)0x37, (byte)0xFE)));
  }

  /// <summary>Test design 6: a push at SP = 0 stores at 0x0100 and wraps SP to 0xFF.</summary>
  [Test]
  public void Pha_AtTheBottomOfTheStack_WrapsSP() {
    var state = At("48", s: 0x00, a: 0x99);
    Mos6502Stepper.Step(state);
    Assert.That((state.Memory.Read(0x0100), Reg(state, "SP")), Is.EqualTo(((byte?)0x99, (byte)0xFF)));
  }

  /// <summary>Test design 7: a pull at SP = 0xFF wraps SP to 0 and loads from 0x0100.</summary>
  [Test]
  public void Pla_AtTheTopOfTheStack_WrapsSP() {
    var state = At("68", s: 0xFF).Bytes(0x0100, "80");
    Mos6502Stepper.Step(state);
    Assert.That((Reg(state, "A"), Reg(state, "SP"), Flags(state)), Is.EqualTo(((byte)0x80, (byte)0x00, "N-----")));
  }

  /// <summary>PLP takes the six flags and ignores bits 4 and 5.</summary>
  [Test]
  public void Plp_IgnoresBits4And5() {
    var state = At("28", s: 0xFE, p: 0xFF).Bytes(0x01FF, "30");
    Mos6502Stepper.Step(state);
    Assert.That(Flags(state), Is.EqualTo("------"));
  }

  /// <summary>RTI pulls the flags, then the program counter without adding one.</summary>
  [Test]
  public void Rti_PullsFlagsThenTheAddress() {
    var state = At("40", s: 0xFC).Bytes(0x01FD, "C3 34 12");
    var step = Mos6502Stepper.Step(state);
    Assert.That((Pc(state), Reg(state, "SP"), Flags(state), step.Fragment.Flow), Is.EqualTo(((ushort)0x1234, (byte)0xFF, "NV--ZC", FlowKind.Return)));
  }

  /// <summary>Test design 15: BRK pushes the address + 2 and the flags with B, sets I, leaves D and traps to the handler.</summary>
  [Test]
  public void Brk_PushesAndTrapsToTheHandler() {
    var state = At("00", p: 0x28).Bytes(0xFFFE, "00 90");
    var step = Mos6502Stepper.Step(state);
    Assert.That((state.Memory.Read(0x01FF), state.Memory.Read(0x01FE), state.Memory.Read(0x01FD)), Is.EqualTo(((byte?)0xC0, (byte?)0x02, (byte?)0x38)));
    Assert.That((Pc(state), Reg(state, "SP"), Flags(state)), Is.EqualTo(((ushort)0x9000, (byte)0xFC, "--DI--")));
    Assert.That(step.Execution.Trace.Outcome, Is.EqualTo(TraceOutcome.Trapped));
    var trap = step.Fragment.Instructions[^1];
    Assert.That((trap.Opcode, trap.Trap!.Kind, trap.Trap.Resumes, step.Fragment.Flow), Is.EqualTo((MachineOpcode.MachineTrap, Core.MachineSemantics.Traps.MachineTrapKind.Breakpoint, false, FlowKind.Trap)));
    Assert.That(step.Fragment.Instructions[^2].Type, Is.EqualTo(MachineType.U16));
  }

  /// <summary>NOP does nothing.</summary>
  [Test]
  public void Nop_HasNoOperations() {
    var state = At("EA");
    var step = Mos6502Stepper.Step(state);
    Assert.That((step.Fragment.Instructions.Length, Pc(state)), Is.EqualTo((0, (ushort)0xC001)));
  }

  /// <summary>Test design 5: a store is one byte store at the computed address, whatever the address names.</summary>
  [TestCase("85 10", 0x0010)]
  [TestCase("8D 50 01", 0x0150)]
  [TestCase("8D 20 D0", 0xD020)]
  [TestCase("8D 00 E0", 0xE000)]
  public void Stores_AreOneUncheckedByteStore(string hex, int address) {
    var stores = Fragment(hex).Instructions.Where(each => each.Opcode == MachineOpcode.Store).ToList();
    Assert.That(stores, Has.Count.EqualTo(1));
    Assert.That((stores[0].Type, stores[0].Operands[0]), Is.EqualTo((MachineType.U8, (MachineOperand)new MachineImmediate((ulong)address))));
  }

  /// <summary>No fragment writes a flag undefined, and value names never repeat between instructions.</summary>
  [Test]
  public void Fragments_NeverUndefineAFlag_AndNameValuesByAddress() {
    var first = Fragment("B1 10", 0xC000);
    var second = Fragment("B1 10", 0xC002);
    var all = first.Instructions.AddRange(second.Instructions);
    Assert.That(all.Select(each => each.Opcode), Has.None.EqualTo(MachineOpcode.FlagUndef));
    var names = all.Select(each => each.Result).OfType<string>().ToList();
    Assert.That(names, Is.Unique);
    Assert.That(names[0], Is.EqualTo("mC000_0"));
  }

  /// <summary>Test design 14: ADC and SBC are not expanded here.</summary>
  [TestCase("69 01", "ADC")]
  [TestCase("E9 01", "SBC")]
  public void AdcAndSbc_AreReportedAsPLY3415(string hex, string mnemonic) {
    var sink = new DiagnosticBag();
    var (_, fragment) = Mos6502Stepper.Expand(Mos6502Stepper.State(Origin).Bytes(Origin, hex), Origin, sink);
    Assert.That((fragment.Instructions.Length, fragment.Flow), Is.EqualTo((0, FlowKind.Invalid)));
    Assert.That(sink.Items.Select(each => each.ToString()), Is.EqualTo(new[] { $"error PLY3415: $C000: {mnemonic} has no semantics in this profile" }));
  }

  private static DisassembledInstruction Decoded(Mos6502Instruction instruction) => new(instruction.Address, instruction.Length, FlowKind.Sequential, [], true, "", instruction);

  /// <summary>Refusals of the port: a payload of another CPU, a state of another ISA, a mode that names no memory, null arguments.</summary>
  [Test]
  public void Expand_RefusesWhatIsNot6502() {
    var semantics = new Mos6502Semantics();
    var sink = new DiagnosticBag();
    var profile = Mos6502Stepper.Profile;
    var lda = new Mos6502Instruction(Origin, 0xA9, Mnemonic.LDA, AddressingMode.Immediate, 1, 2, null);
    Assert.That(semantics.Isa, Is.EqualTo("mos6502"));
    Assert.That(() => semantics.Expand(Decoded(lda) with { Payload = "LDA #1" }, profile, sink), Throws.ArgumentException.With.Message.Contains("no 6502 instruction"));
    Assert.That(() => semantics.Expand(Decoded(lda), MachineTesting.Profile("test-m32"), sink), Throws.ArgumentException.With.Message.Contains("'test-m32', not 'mos6502'"));
    Assert.That(() => semantics.Expand(Decoded(lda with { Opcode = 0xAD, Mode = AddressingMode.Implied }), profile, sink), Throws.ArgumentException.With.Message.Contains("mode Implied names no memory"));
    Assert.That(() => semantics.Expand(null!, profile, sink), Throws.ArgumentNullException);
    Assert.That(() => semantics.Expand(Decoded(lda), null!, sink), Throws.ArgumentNullException);
    Assert.That(() => semantics.Expand(Decoded(lda), profile, null!), Throws.ArgumentNullException);
  }

  /// <summary>The status byte: bit 5 always set, bit 4 as asked, the six flags at their bits.</summary>
  [TestCase(0x00, false, 0x20)]
  [TestCase(0x00, true, 0x30)]
  [TestCase(0xCF, false, 0xEF)]
  [TestCase(0xFF, true, 0xFF)]
  public void StatusByte_PacksAndUnpacks(int flags, bool breakBit, int packed) {
    var unpacked = StatusByte.Unpack((byte)flags);
    Assert.That(StatusByte.Pack(unpacked, breakBit), Is.EqualTo((byte)packed));
    Assert.That(StatusByte.Unpack((byte)packed), Is.EqualTo(unpacked));
  }

  /// <summary>The status bits name the flags of the profile.</summary>
  [Test]
  public void StatusByte_BitsMatchTheProfile() {
    foreach (var (flag, bit) in StatusByte.Bits)
      Assert.That(Mos6502Stepper.Profile.Flag(flag)!.Bit, Is.EqualTo(bit), flag);
  }

}
