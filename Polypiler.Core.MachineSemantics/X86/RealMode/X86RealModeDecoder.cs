using System;
using System.Buffers.Binary;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.MachineSemantics.X86.RealMode;

/// <summary>Decodes immediate word moves, software interrupts and near returns on the 8086.</summary>
public sealed class X86RealModeDecoder {

  [Diagnostic]
  private static readonly DiagnosticDescriptor _unsupportedOpcode = new("PLY3602", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "{0:X4}:{1:X4}: opcode 0x{2:X2} is outside the supported 8086 decoder subset", "x86.decode.subset");

  [Diagnostic]
  private static readonly DiagnosticDescriptor _truncatedInstruction = new("PLY3603", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0:X4}:{1:X4}: instruction is truncated after {2} byte(s)", "x86.decode.truncated");

  /// <summary>Reads one instruction without fetching beyond its encoding.</summary>
  /// <param name="source">The bytes at physical addresses.</param>
  /// <param name="segment">The 16-bit code segment.</param>
  /// <param name="offset">The 16-bit instruction pointer.</param>
  /// <param name="sink">Receives a diagnostic when the instruction cannot be decoded.</param>
  /// <returns>The decoded instruction, or <see langword="null"/> after a diagnostic.</returns>
  /// <exception cref="ArgumentNullException">The source or diagnostic sink was null.</exception>
  public X86Instruction? Decode(IMachineCodeSource source, ushort segment, ushort offset, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(sink);

    if (source.ByteAt(PhysicalAddress(segment, offset)) is not { } opcode)
      return Truncated(sink, segment, offset, 0);

    var (mnemonic, length) = opcode switch {
      >= 0xb8 and <= 0xbf => (X86Mnemonic.Mov, 3),
      0xcd => (X86Mnemonic.Int, 2),
      0xc3 => (X86Mnemonic.Ret, 1),
      _ => default
    };
    if (length == 0) {
      sink.Report(Diagnostic.Create(_unsupportedOpcode, null, segment, offset, opcode));
      return null;
    }

    var bytes = new byte[length];
    bytes[0] = opcode;
    for (var index = 1; index < bytes.Length; ++index) {
      var nextOffset = unchecked((ushort)(offset + index));
      if (source.ByteAt(PhysicalAddress(segment, nextOffset)) is not { } value)
        return Truncated(sink, segment, offset, index);
      bytes[index] = value;
    }

    return mnemonic switch {
      X86Mnemonic.Mov => new(segment, offset, bytes, mnemonic, new X86Operand.Reg16((X86Register16)(opcode - 0xb8)),
        new X86Operand.Imm16(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(1)))),
      X86Mnemonic.Int => new(segment, offset, bytes, mnemonic, new X86Operand.Imm8(bytes[1]), null),
      _ => new(segment, offset, bytes, mnemonic, null, null)
    };
  }

  private static uint PhysicalAddress(ushort segment, ushort offset) => (uint)((segment << 4) + offset) & 0xfffff;

  private static X86Instruction? Truncated(IDiagnosticSink sink, ushort segment, ushort offset, int bytesRead) {
    sink.Report(Diagnostic.Create(_truncatedInstruction, null, segment, offset, bytesRead));
    return null;
  }

}
