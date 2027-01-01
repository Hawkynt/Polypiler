using System;

namespace Polypiler.Core.MachineSemantics.X86.RealMode;

/// <summary>The decoded 8086 instruction family.</summary>
public enum X86Mnemonic {

  /// <summary>Move an immediate to a register.</summary>
  Mov,

  /// <summary>Software interrupt.</summary>
  Int,

  /// <summary>Near return.</summary>
  Ret

}

/// <summary>The eight 8086 word registers in their opcode encoding order.</summary>
public enum X86Register16 {

  /// <summary>Accumulator.</summary>
  Ax = 0,

  /// <summary>Count register.</summary>
  Cx = 1,

  /// <summary>Data register.</summary>
  Dx = 2,

  /// <summary>Base register.</summary>
  Bx = 3,

  /// <summary>Stack pointer.</summary>
  Sp = 4,

  /// <summary>Base pointer.</summary>
  Bp = 5,

  /// <summary>Source index.</summary>
  Si = 6,

  /// <summary>Destination index.</summary>
  Di = 7

}

/// <summary>One explicitly encoded operand of an 8086 instruction.</summary>
public abstract record X86Operand {

  /// <summary>A word register selected by the opcode.</summary>
  /// <param name="Register">The selected register.</param>
  public sealed record Reg16(X86Register16 Register) : X86Operand;

  /// <summary>An unsigned byte immediate.</summary>
  /// <param name="Value">The encoded value.</param>
  public sealed record Imm8(byte Value) : X86Operand;

  /// <summary>A little-endian word immediate.</summary>
  /// <param name="Value">The encoded value.</param>
  public sealed record Imm16(ushort Value) : X86Operand;

}

/// <summary>A decoded instruction at an 8086 logical address.</summary>
/// <param name="Segment">The code segment.</param>
/// <param name="Offset">The offset within that segment.</param>
/// <param name="Bytes">The original bytes in decode order.</param>
/// <param name="Mnemonic">The instruction family.</param>
/// <param name="Op1">The first explicit operand, if any.</param>
/// <param name="Op2">The second explicit operand, if any.</param>
public readonly record struct X86Instruction(ushort Segment, ushort Offset, ReadOnlyMemory<byte> Bytes, X86Mnemonic Mnemonic, X86Operand? Op1, X86Operand? Op2);
