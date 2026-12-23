using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.X86.RealMode;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.MachineSemantics;

[TestFixture]
public sealed class X86RealModeDecoderTests {

  [TestCase(0xb8, X86Register16.Ax, 0x0000)]
  [TestCase(0xb9, X86Register16.Cx, 0x0001)]
  [TestCase(0xba, X86Register16.Dx, 0x0080)]
  [TestCase(0xbb, X86Register16.Bx, 0x0100)]
  [TestCase(0xbc, X86Register16.Sp, 0x7fff)]
  [TestCase(0xbd, X86Register16.Bp, 0x8000)]
  [TestCase(0xbe, X86Register16.Si, 0x8123)]
  [TestCase(0xbf, X86Register16.Di, 0xffff)]
  public void MovReadsTheRegisterSelectorAndLittleEndianImmediate(int opcode, X86Register16 register, int immediate) {
    byte[] bytes = [(byte)opcode, (byte)immediate, (byte)(immediate >> 8)];
    var source = Contiguous(bytes);
    var instruction = Decode(source);
    Assert.Multiple(() => {
      Assert.That((instruction.Segment, instruction.Offset), Is.EqualTo(((ushort)0x0100, (ushort)0x0100)));
      Assert.That(instruction.Mnemonic, Is.EqualTo(X86Mnemonic.Mov));
      Assert.That(instruction.Op1, Is.EqualTo(new X86Operand.Reg16(register)));
      Assert.That(instruction.Op2, Is.EqualTo(new X86Operand.Imm16((ushort)immediate)));
      Assert.That(instruction.Bytes.ToArray(), Is.EqualTo(bytes));
      Assert.That(source.Reads, Is.EqualTo(new ulong[] { 0x1100, 0x1101, 0x1102 }));
    });
  }

  [TestCase(0x00)]
  [TestCase(0xff)]
  public void InterruptReadsAnUnsignedVector(int vector) {
    byte[] bytes = [0xcd, (byte)vector];
    var source = Contiguous(bytes);
    var instruction = Decode(source);
    Assert.Multiple(() => {
      Assert.That(instruction.Mnemonic, Is.EqualTo(X86Mnemonic.Int));
      Assert.That(instruction.Op1, Is.EqualTo(new X86Operand.Imm8((byte)vector)));
      Assert.That(instruction.Op2, Is.Null);
      Assert.That(instruction.Bytes.ToArray(), Is.EqualTo(bytes));
      Assert.That(source.Reads, Is.EqualTo(new ulong[] { 0x1100, 0x1101 }));
    });
  }

  [Test]
  public void NearReturnUsesOneByte() {
    var source = new CodeSource(address => address == 0x1100 ? (byte)0xc3 : throw new AssertionException("read after RET"));
    var instruction = Decode(source);
    Assert.Multiple(() => {
      Assert.That(instruction.Mnemonic, Is.EqualTo(X86Mnemonic.Ret));
      Assert.That(instruction.Op1, Is.Null);
      Assert.That(instruction.Op2, Is.Null);
      Assert.That(instruction.Bytes.ToArray(), Is.EqualTo(new byte[] { 0xc3 }));
      Assert.That(source.Reads, Is.EqualTo(new ulong[] { 0x1100 }));
    });
  }

  [TestCase("90")]
  [TestCase("66")]
  public void OpcodeOutsideTheSubsetMakesOneDiagnostic(string encoding) {
    var source = Contiguous(Convert.FromHexString(encoding));
    var diagnostics = new DiagnosticBag();
    Assert.That(new X86RealModeDecoder().Decode(source, 0x0100, 0x0100, diagnostics), Is.Null);
    var diagnostic = diagnostics.Items.Single();
    Assert.Multiple(() => {
      Assert.That((diagnostic.Code, diagnostic.ExitCode), Is.EqualTo(("PLY3602", (ExitCode?)ExitCode.UnsupportedConstruct)));
      Assert.That(diagnostic.Message, Does.Contain("0100:0100").And.Contain(encoding));
      Assert.That(source.Reads, Is.EqualTo(new ulong[] { 0x1100 }));
    });
  }

  [TestCase("", 0)]
  [TestCase("CD", 1)]
  [TestCase("B8", 1)]
  [TestCase("B82A", 2)]
  public void TruncationReportsTheFirstMissingByte(string encoding, int bytesRead) {
    var source = Contiguous(Convert.FromHexString(encoding));
    var diagnostics = new DiagnosticBag();
    Assert.That(new X86RealModeDecoder().Decode(source, 0x0100, 0x0100, diagnostics), Is.Null);
    var diagnostic = diagnostics.Items.Single();
    Assert.Multiple(() => {
      Assert.That((diagnostic.Code, diagnostic.ExitCode), Is.EqualTo(("PLY3603", (ExitCode?)ExitCode.InvalidSource)));
      Assert.That(diagnostic.Message, Does.Contain($"0100:0100: instruction is truncated after {bytesRead} byte(s)"));
      Assert.That(source.Reads, Is.EqualTo(Enumerable.Range(0, bytesRead + 1).Select(index => (ulong)(0x1100 + index))));
    });
  }

  [Test]
  public void InstructionBytesWrapTheOffsetBeforeApplyingTheSegment() {
    var memory = new Dictionary<ulong, byte> { [0x10fff] = 0xb8, [0x1000] = 0x2a, [0x1001] = 0x4c };
    var source = new CodeSource(address => memory[address]);
    var instruction = Decode(source, 0x0100, 0xffff);
    Assert.Multiple(() => {
      Assert.That(instruction.Op2, Is.EqualTo(new X86Operand.Imm16(0x4c2a)));
      Assert.That(source.Reads, Is.EqualTo(new ulong[] { 0x10fff, 0x1000, 0x1001 }));
    });
  }

  [Test]
  public void InstructionBytesWrapAtThePhysicalAddressLimit() {
    var memory = new Dictionary<ulong, byte> { [0xfffff] = 0xcd, [0] = 0x21 };
    var source = new CodeSource(address => memory[address]);
    var instruction = Decode(source, 0xffff, 0x000f);
    Assert.Multiple(() => {
      Assert.That(instruction.Op1, Is.EqualTo(new X86Operand.Imm8(0x21)));
      Assert.That(source.Reads, Is.EqualTo(new ulong[] { 0xfffff, 0 }));
    });
  }

  [Test]
  public void DecodedInstructionsMatchTheCapturedDisassembly() {
    var bytes = File.ReadAllBytes(Fixture("decode.bin"));
    var source = Contiguous(bytes);
    var disassembly = new List<string>();
    for (var offset = 0x100; offset < 0x100 + bytes.Length;) {
      var instruction = Decode(source, offset: (ushort)offset);
      var encoded = Convert.ToHexString(instruction.Bytes.Span);
      disassembly.Add(string.Create(CultureInfo.InvariantCulture, $"{offset:X8}  {encoded,-18}{NasmFormatter.Format(instruction)}"));
      offset += instruction.Bytes.Length;
    }
    Assert.That(disassembly, Is.EqualTo(File.ReadAllLines(Fixture("decode.txt"))));
  }

  [Test]
  public void ArgumentsMustProvideSourceAndDiagnostics() {
    var decoder = new X86RealModeDecoder();
    Assert.That(() => decoder.Decode(null!, 0, 0, new DiagnosticBag()), Throws.ArgumentNullException);
    Assert.That(() => decoder.Decode(Contiguous([]), 0, 0, null!), Throws.ArgumentNullException);
    Assert.That(() => NasmFormatter.Format(default), Throws.ArgumentException);
  }

  private static string Fixture(string file)
    => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "decode-exit", file);

  private static X86Instruction Decode(CodeSource source, ushort segment = 0x0100, ushort offset = 0x0100) {
    var diagnostics = new DiagnosticBag();
    return new X86RealModeDecoder().Decode(source, segment, offset, diagnostics)
      ?? throw new AssertionException(string.Join("\n", diagnostics.Items));
  }

  private static CodeSource Contiguous(byte[] bytes)
    => new(address => address >= 0x1100 && address - 0x1100 < (ulong)bytes.Length ? bytes[(int)(address - 0x1100)] : null);

  private sealed class CodeSource(Func<ulong, byte?> read) : IMachineCodeSource {

    public List<ulong> Reads { get; } = [];

    public byte? ByteAt(ulong address) {
      this.Reads.Add(address);
      return read(address);
    }

  }

}
