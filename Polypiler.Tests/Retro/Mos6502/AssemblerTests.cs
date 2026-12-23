using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Mos6502.Assembly;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>
/// <see cref="Mos6502Assembler"/>, <see cref="BranchRelaxation"/> and <see cref="AsmTextWriter"/> (#1019), one test per
/// row of the issue's coverage table; the comparison with the independent ca65/ld65 is <c>Mos6502AssemblerCrossTests</c>.
/// </summary>
[TestFixture]
public sealed class AssemblerTests {

  private static readonly Mos6502Assembler _assembler = new();

  private static Instruction I(Mnemonic mnemonic, AddressingMode mode, Operand operand = default) => new(mnemonic, mode, operand);

  private static (AssembledObject Object, List<Diagnostic> Diagnostics) Assemble(params AsmItem[] items) {
    var sink = new DiagnosticBag();
    var assembled = _assembler.Assemble(items, sink);
    return (assembled, [.. sink.Items]);
  }

  private static byte[] Code(params AsmItem[] items) {
    var (assembled, diagnostics) = Assemble(items);
    Assert.That(diagnostics, Is.Empty, string.Join("; ", diagnostics));
    return [.. assembled.Segments[BranchRelaxation.DefaultSegment].Bytes];
  }

  private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal));

  private static Diagnostic Refused(params AsmItem[] items) => Assemble(items).Diagnostics.Single();

  private static readonly AsmItem[] _sum8 = [
    new Origin(0xC000),
    I(Mnemonic.LDA, AddressingMode.Immediate, Operand.Number(0)),
    I(Mnemonic.TAY, AddressingMode.Implied),
    new LabelDef("loop"),
    I(Mnemonic.CLC, AddressingMode.Implied),
    I(Mnemonic.ADC, AddressingMode.IndirectIndexedY, Operand.Number(0xFB)),
    I(Mnemonic.INY, AddressingMode.Implied),
    I(Mnemonic.CPY, AddressingMode.Absolute, Operand.Number(0xFD)),
    I(Mnemonic.BNE, AddressingMode.Relative, Operand.Of("loop")),
    I(Mnemonic.STA, AddressingMode.Absolute, Operand.Number(0xFE)),
    I(Mnemonic.RTS, AddressingMode.Implied)
  ];

  [Test]
  public void Sum8_IsTheCommittedImage()
    => Assert.That(Code(_sum8), Is.EqualTo(File.ReadAllBytes(Path.Combine(ProfileTests.Fixtures, "sum8.bin"))));

  [TestCase(Mnemonic.LDA, AddressingMode.Immediate, 0x01, false, "A9 01")]
  [TestCase(Mnemonic.LDA, AddressingMode.Absolute, 0x10, false, "A5 10")]
  [TestCase(Mnemonic.LDA, AddressingMode.Absolute, 0x10, true, "AD 10 00")]
  [TestCase(Mnemonic.LDA, AddressingMode.AbsoluteX, 0xFF, false, "B5 FF")]
  [TestCase(Mnemonic.LDX, AddressingMode.AbsoluteY, 0x10, false, "B6 10")]
  [TestCase(Mnemonic.LDA, AddressingMode.AbsoluteY, 0x10, false, "B9 10 00")]
  [TestCase(Mnemonic.STA, AddressingMode.AbsoluteX, 0xC000, false, "9D 00 C0")]
  [TestCase(Mnemonic.LDA, AddressingMode.Absolute, 0x100, false, "AD 00 01")]
  [TestCase(Mnemonic.ADC, AddressingMode.IndirectIndexedY, 0xFB, false, "71 FB")]
  [TestCase(Mnemonic.JMP, AddressingMode.Indirect, 0x10FF, false, "6C FF 10")]
  [TestCase(Mnemonic.JMP, AddressingMode.Absolute, 0x0010, false, "4C 10 00")]
  [TestCase(Mnemonic.ASL, AddressingMode.Accumulator, 0, false, "0A")]
  [TestCase(Mnemonic.LDA, AddressingMode.ZeroPage, 0x10, false, "A5 10")]
  public void Instruction_EncodesItsDocumentedBytes(Mnemonic mnemonic, AddressingMode mode, int operand, bool force, string bytes)
    => Assert.That(Code(new Origin(0xC000), new Instruction(mnemonic, mode, Operand.Number(operand)) { ForceAbsolute = force }), Is.EqualTo(Hex(bytes)));

  /// <summary>Round trip: every documented pair decodes back to its item.</summary>
  [Test]
  public void EveryDocumentedPair_DecodesBackToItsItem() {
    foreach (var info in OpcodeTable.Documented) {
      var operand = info.Mode switch {
        AddressingMode.Relative => Operand.Of("here"),
        AddressingMode.Implied or AddressingMode.Accumulator => default,
        _ => Operand.Number(info.Length == 2 ? 0x12 : 0x3456)
      };
      var bytes = Code(new Origin(0x8000), new LabelDef("here"), new Instruction(info.Mnemonic, info.Mode, operand));
      var decoded = new Mos6502Decoder().Decode(new Source(0x8000, bytes), 0x8000, new DiagnosticBag())!.Value;
      Assert.That((decoded.Mnemonic, decoded.Mode, decoded.Length), Is.EqualTo((info.Mnemonic, info.Mode, info.Length)), $"{info.Opcode:X2}");
      Assert.That(decoded.Mode == AddressingMode.Relative ? decoded.BranchTarget : decoded.Operand, Is.EqualTo(info.Mode == AddressingMode.Relative ? (ushort?)0x8000 : (ushort?)(ushort)operand.Offset));
    }
  }

  private sealed class Source(ushort start, byte[] content) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= start && address - start < (ulong)content.Length ? content[address - start] : null;

  }

  [Test]
  public void ALabelOfTheZeroPageSegment_TakesTheZeroPageForm_AndAZeroPageFixup() {
    var (assembled, diagnostics) = Assemble(
      new Segment(BranchRelaxation.ZeroPageSegment), new LabelDef("ptr"), new Reserve(2),
      new Segment(BranchRelaxation.DefaultSegment), I(Mnemonic.LDA, AddressingMode.Absolute, Operand.Of("ptr", 1)), I(Mnemonic.RTS, AddressingMode.Implied));
    Assert.That(diagnostics, Is.Empty);
    Assert.That(assembled.Segments["CODE"].Bytes, Is.EqualTo(Hex("A5 00 60")));
    Assert.That(assembled.Fixups, Is.EqualTo(new[] { new Fixup("CODE", 1, FixupKind.ZeroPage, "ptr", 1) }));
    Assert.That((assembled.Segments["ZEROPAGE"].Bytes.Length, assembled.Segments["ZEROPAGE"].Origin, assembled.Labels["ptr"]), Is.EqualTo((2, (ushort?)null, new LabelRef("ZEROPAGE", 0, null))));
  }

  [Test]
  public void AForwardLabelOfAnotherSegment_TakesTheAbsoluteForm_AndAWordFixup() {
    var (assembled, diagnostics) = Assemble(
      new Origin(0xC000), I(Mnemonic.STA, AddressingMode.Absolute, Operand.Of("cell")), I(Mnemonic.LDA, AddressingMode.Immediate, Operand.Of("cell").Low),
      I(Mnemonic.LDX, AddressingMode.Immediate, Operand.Of("cell", 2).High),
      new Segment("DATA"), new LabelDef("cell"), new Bytes(new byte[] { 1, 2 }), new Words([Operand.Of("cell"), Operand.Number(0xBEEF)]));
    Assert.That(diagnostics, Is.Empty);
    Assert.That(assembled.Segments["CODE"].Bytes, Is.EqualTo(Hex("8D 00 00 A9 00 A2 00")));
    Assert.That(assembled.Segments["DATA"].Bytes, Is.EqualTo(Hex("01 02 00 00 EF BE")));
    Assert.That(assembled.Fixups, Is.EqualTo(new[] {
      new Fixup("CODE", 1, FixupKind.Word, "cell", 0), new Fixup("CODE", 4, FixupKind.Low, "cell", 0),
      new Fixup("CODE", 6, FixupKind.High, "cell", 2), new Fixup("DATA", 2, FixupKind.Word, "cell", 0)
    }));
  }

  [Test]
  public void LabelsAfterAnOrigin_ResolveToAddresses() {
    var bytes = Code(new Origin(0xC000), I(Mnemonic.LDA, AddressingMode.Immediate, Operand.Of("data").Low), I(Mnemonic.LDX, AddressingMode.Immediate, Operand.Of("data", -1).High),
      I(Mnemonic.JMP, AddressingMode.Absolute, Operand.Of("data", 1)), new LabelDef("data"), new Words([Operand.Of("data")]), new Reserve(2), new Bytes(new byte[] { 9 }));
    Assert.That(bytes, Is.EqualTo(Hex("A9 07 A2 C0 4C 08 C0 07 C0 00 00 09")));
  }

  [Test]
  public void ABranchWithinRange_StaysShort_AtBothEndsOfTheRange() {
    var forward = Code(new Origin(0xC000), I(Mnemonic.BEQ, AddressingMode.Relative, Operand.Of("t")), new Reserve(127), new LabelDef("t"));
    Assert.That(forward[..2], Is.EqualTo(Hex("F0 7F")));
    var backward = Code(new Origin(0xC000), new LabelDef("t"), new Reserve(126), I(Mnemonic.BCC, AddressingMode.Relative, Operand.Of("t")));
    Assert.That(backward[^2..], Is.EqualTo(Hex("90 80")));
  }

  [TestCase(Mnemonic.BNE, "F0")]
  [TestCase(Mnemonic.BEQ, "D0")]
  [TestCase(Mnemonic.BCC, "B0")]
  [TestCase(Mnemonic.BCS, "90")]
  [TestCase(Mnemonic.BMI, "10")]
  [TestCase(Mnemonic.BPL, "30")]
  [TestCase(Mnemonic.BVC, "70")]
  [TestCase(Mnemonic.BVS, "50")]
  public void ABranchOutOfRange_IsTheInverseBranchOverAJump(Mnemonic branch, string inverse) {
    var bytes = Code(new Origin(0xC000), I(branch, AddressingMode.Relative, Operand.Of("far")), new Reserve(128), new LabelDef("far"));
    Assert.That(bytes[..5], Is.EqualTo(Hex($"{inverse} 03 4C 85 C0")));
  }

  [Test]
  public void RelaxationCascades_AndNeverShrinksABranch() {
    // The first branch is in range until the second becomes long and pushes its target out of reach.
    AsmItem[] items = [new Origin(0x1000), I(Mnemonic.BNE, AddressingMode.Relative, Operand.Of("end")), new Reserve(124),
      I(Mnemonic.BEQ, AddressingMode.Relative, Operand.Of("far")), new LabelDef("end"), new Reserve(200), new LabelDef("far")];
    var plan = BranchRelaxation.Relax(items, new DiagnosticBag());
    Assert.That((plan.IsLong(1), plan.IsLong(3)), Is.EqualTo((true, true)));
    Assert.That(Code(items)[..5], Is.EqualTo(Hex("F0 03 4C 86 10")));
  }

  [Test]
  public void ABranchToAnotherSegment_IsAlwaysLong() {
    var (assembled, diagnostics) = Assemble(I(Mnemonic.BCS, AddressingMode.Relative, Operand.Of("away")), new Segment("OTHER"), new LabelDef("away"));
    Assert.That(diagnostics, Is.Empty);
    Assert.That(assembled.Segments["CODE"].Bytes, Is.EqualTo(Hex("90 03 4C 00 00")));
    Assert.That(assembled.Fixups.Single(), Is.EqualTo(new Fixup("CODE", 3, FixupKind.Word, "away", 0)));
  }

  [Test]
  public void ABranchWithoutAnOrigin_UsesOffsetsInItsSegment() {
    var (assembled, _) = Assemble(new LabelDef("top"), I(Mnemonic.NOP, AddressingMode.Implied), I(Mnemonic.BVC, AddressingMode.Relative, Operand.Of("top")));
    Assert.That(assembled.Segments["CODE"].Bytes, Is.EqualTo(Hex("EA 50 FD")));
    Assert.That((assembled.Segments["CODE"].Origin, assembled.Labels["top"]), Is.EqualTo(((ushort?)null, new LabelRef("CODE", 0, null))));
  }

  [Test]
  public void AnOriginBetweenBranchAndTarget_IsMeasuredInAddresses() {
    var bytes = Code(new Origin(0xC000), I(Mnemonic.BNE, AddressingMode.Relative, Operand.Of("t")), new Origin(0xC010), new LabelDef("t"));
    Assert.That(bytes, Is.EqualTo(Hex("D0 0E")));
    var unknown = Code(I(Mnemonic.BNE, AddressingMode.Relative, Operand.Of("t")), new Origin(0xC010), new LabelDef("t"));
    Assert.That(unknown, Is.EqualTo(Hex("F0 03 4C 10 C0")));
  }

  [TestCase(Mnemonic.STX, AddressingMode.AbsoluteX, 0x1000, "STX has no AbsoluteX addressing mode")]
  [TestCase(Mnemonic.JMP, AddressingMode.ZeroPage, 0x10, "JMP has no ZeroPage addressing mode")]
  [TestCase(Mnemonic.LDA, AddressingMode.Indirect, 0x1000, "LDA has no Indirect addressing mode")]
  [TestCase(Mnemonic.LDA, AddressingMode.Relative, 0, "LDA has no Relative addressing mode")]
  [TestCase(Mnemonic.STX, AddressingMode.AbsoluteX, 0x10, "STX has no AbsoluteX addressing mode")]
  public void AnInstructionTheChipLacks_IsPLY3430(Mnemonic mnemonic, AddressingMode mode, int operand, string message) {
    var (assembled, diagnostics) = Assemble(I(mnemonic, mode, Operand.Number(operand)), I(Mnemonic.RTS, AddressingMode.Implied));
    Assert.That(diagnostics.Select(item => (item.Code, item.Message, item.ExitCode)), Is.EqualTo(new[] { ("PLY3430", message, (ExitCode?)ExitCode.InternalError) }));
    Assert.That(assembled.Segments["CODE"].Bytes, Is.EqualTo(Hex("60")), "the refused item has no bytes");
  }

  [TestCase(AddressingMode.Immediate, 256, "operand $0100 does not fit Immediate")]
  [TestCase(AddressingMode.Immediate, -1, "operand -$0001 does not fit Immediate")]
  [TestCase(AddressingMode.ZeroPage, 0x100, "operand $0100 does not fit ZeroPage")]
  [TestCase(AddressingMode.Absolute, 0x10000, "operand $10000 does not fit Absolute")]
  public void AnOperandOutsideItsField_IsPLY3431(AddressingMode mode, int value, string message) {
    var diagnostic = Refused(I(Mnemonic.LDA, mode, Operand.Number(value)));
    Assert.That((diagnostic.Code, diagnostic.ExitCode), Is.EqualTo(("PLY3431", (ExitCode?)ExitCode.InternalError)));
    Assert.That(diagnostic.Message, Does.StartWith("operand ").And.EndWith(message[message.IndexOf(" does", StringComparison.Ordinal)..]));
  }

  [Test]
  public void AZeroPageLabelAboveThePage_AndABranchToANumber_ArePLY3431() {
    Assert.That(Refused(new Origin(0x0200), new LabelDef("high"), I(Mnemonic.LDA, AddressingMode.ZeroPage, Operand.Of("high"))).Message, Is.EqualTo("operand high does not fit ZeroPage"));
    Assert.That(Refused(I(Mnemonic.BNE, AddressingMode.Relative, Operand.Number(0xC000))).Message, Is.EqualTo("operand $C000 does not fit Relative"));
  }

  [Test]
  public void AnUndefinedLabel_IsPLY3432_OncePerLabel() {
    var (assembled, diagnostics) = Assemble(I(Mnemonic.JMP, AddressingMode.Absolute, Operand.Of("nowhere")), I(Mnemonic.LDA, AddressingMode.Immediate, Operand.Of("nowhere").Low),
      I(Mnemonic.BNE, AddressingMode.Relative, Operand.Of("missing")));
    Assert.That(diagnostics.Select(item => (item.Code, item.Message)), Is.EqualTo(new[] { ("PLY3432", "label 'nowhere' is not defined"), ("PLY3432", "label 'missing' is not defined") }));
    Assert.That(assembled.Segments["CODE"].Bytes, Is.EqualTo(Hex("4C 00 00 A9 00 F0 03 4C 00 00")));
  }

  [Test]
  public void ALabelDefinedTwice_IsPLY3433_AndTheFirstStays() {
    var (assembled, diagnostics) = Assemble(new Origin(0xC000), new LabelDef("x"), I(Mnemonic.NOP, AddressingMode.Implied), new LabelDef("x"), I(Mnemonic.JMP, AddressingMode.Absolute, Operand.Of("x")));
    Assert.That(diagnostics.Select(item => (item.Code, item.Message, item.ExitCode)), Is.EqualTo(new[] { ("PLY3433", "label 'x' is defined twice", (ExitCode?)ExitCode.InternalError) }));
    Assert.That(assembled.Segments["CODE"].Bytes, Is.EqualTo(Hex("EA 4C 00 C0")));
  }

  [Test]
  public void TheText_OfSum8() {
    var file = _assembler.Write("sum8", AsmTextWriter.ToLines(_sum8));
    Assert.That((file.Path, file.Content), Is.EqualTo(("sum8.s", string.Join('\n',
      "        .setcpu \"6502\"",
      "        .org    $C000",
      "        LDA     #$00",
      "        TAY",
      "loop:",
      "        CLC",
      "        ADC     ($FB),Y",
      "        INY",
      "        CPY     $FD",
      "        BNE     loop",
      "        STA     $FE",
      "        RTS",
      ""))));
  }

  [Test]
  public void TheText_SizesEveryOperandAsTheAssemblerDid() {
    AsmItem[] items = [
      new Segment("ZEROPAGE"), new LabelDef("ptr"), new Reserve(2), new Segment("CODE"),
      new Instruction(Mnemonic.LDA, AddressingMode.Absolute, Operand.Number(0x10)) { ForceAbsolute = true },
      I(Mnemonic.LDA, AddressingMode.AbsoluteX, Operand.Of("ptr")), I(Mnemonic.STX, AddressingMode.AbsoluteY, Operand.Of("ptr", 1)),
      I(Mnemonic.JMP, AddressingMode.Absolute, Operand.Of("far")), I(Mnemonic.LDA, AddressingMode.Immediate, Operand.Of("far", -2).High),
      I(Mnemonic.LDA, AddressingMode.IndexedIndirectX, Operand.Number(0x12)), I(Mnemonic.JMP, AddressingMode.Indirect, Operand.Of("far")),
      I(Mnemonic.ROL, AddressingMode.Accumulator), I(Mnemonic.BNE, AddressingMode.Relative, Operand.Of("far")),
      new Bytes(Enumerable.Range(0, 17).Select(value => (byte)value).ToArray()), new Words([Operand.Of("ptr"), Operand.Number(1)]), new Reserve(130), new LabelDef("far")
    ];
    var text = string.Join('\n', AsmTextWriter.ToLines(items).Select(AsmTextWriter.Render));
    Assert.That(text, Is.EqualTo(string.Join('\n',
      "        .setcpu \"6502\"",
      "        .segment \"ZEROPAGE\"",
      "ptr:",
      "        .res    2",
      "        .segment \"CODE\"",
      "        LDA     a:$0010",
      "        LDA     z:ptr,X",
      "        STX     z:ptr+1,Y",
      "        JMP     far",
      "        LDA     #>(far-2)",
      "        LDA     ($12,X)",
      "        JMP     (far)",
      "        ROL     A",
      "        BEQ     *+5",
      "        JMP     far",
      "        .byte   $00,$01,$02,$03,$04,$05,$06,$07,$08,$09,$0A,$0B,$0C,$0D,$0E,$0F",
      "        .byte   $10",
      "        .word   ptr,$0001",
      "        .res    130",
      "far:")));
  }

  [Test]
  public void Render_PlacesLabelsMnemonicsAndComments() {
    Assert.That(AsmTextWriter.Render(new("start", "NOP", [], null)), Is.EqualTo("start:  NOP"));
    Assert.That(AsmTextWriter.Render(new("averylonglabel", "LDA", ["#$01"], "one")), Is.EqualTo("averylonglabel: LDA     #$01 ; one"));
    Assert.That(AsmTextWriter.Render(new(null, null, [], "note")), Is.EqualTo("; note"));
    Assert.That(AsmTextWriter.Render(new(null, null, [], null)), Is.Empty);
  }

  [Test]
  public void ThePort_IsCa65Of6502() => Assert.That((_assembler.Isa, _assembler.Dialect), Is.EqualTo(("mos6502", "ca65")));

  [Test]
  public void Operand_Text() {
    Assert.That(new[] { Operand.Number(5).ToString(), Operand.Number(0x1234).ToString(), Operand.Of("a", 3).Low.ToString(), Operand.Of("a", -3).ToString(), Operand.Number(-1).ToString() },
      Is.EqualTo(new[] { "$05", "$1234", "<(a+3)", "a-3", "-$0001" }));
  }

  [Test]
  public void AnEmptyProgram_HasNoSegments() {
    var (assembled, diagnostics) = Assemble();
    Assert.That((assembled.Segments.Count, assembled.Fixups.Length, assembled.Labels.Count, diagnostics.Count), Is.EqualTo((0, 0, 0, 0)));
  }

  [Test]
  public void ItemsCompareByValue() {
    byte[] data = [1, 2];
    var bytes = new Bytes(data);
    var words = new Words([Operand.Number(1)]);
    var segment = new SegmentBytes("A", [1], null);
    Assert.That(bytes, Is.EqualTo(new Bytes(new byte[] { 1, 2 })));
    Assert.That(words, Is.EqualTo(new Words([Operand.Number(1)])));
    Assert.That(segment, Is.EqualTo(new SegmentBytes("A", [1], null)));
    Assert.That(new Bytes(new byte[] { 1 }).GetHashCode(), Is.EqualTo(new Bytes(new byte[] { 2 }).GetHashCode()));
  }

  [Test]
  public void Inverse_RefusesANonBranch()
    => Assert.That(() => BranchRelaxation.Inverse(Mnemonic.JMP), Throws.TypeOf<ArgumentOutOfRangeException>());

  [Test]
  public void NullArguments_AreRefused() {
    var sink = new DiagnosticBag();
    Assert.That(() => _assembler.Assemble(null!, sink), Throws.ArgumentNullException);
    Assert.That(() => _assembler.Assemble([], null!), Throws.ArgumentNullException);
    Assert.That(() => _assembler.Assemble([null!], sink), Throws.ArgumentNullException);
    Assert.That(() => _assembler.Write(null!, []), Throws.ArgumentNullException);
    Assert.That(() => _assembler.Write("u", null!), Throws.ArgumentNullException);
    Assert.That(() => AsmTextWriter.ToLines(null!), Throws.ArgumentNullException);
    Assert.That(() => AsmTextWriter.Render(null!), Throws.ArgumentNullException);
  }

}
