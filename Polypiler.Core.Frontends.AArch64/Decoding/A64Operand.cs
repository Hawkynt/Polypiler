namespace Polypiler.Core.Frontends.AArch64.Decoding;

/// <summary>What register number 31 means in one operand position (Arm ARM C1.2.5).</summary>
public enum RegisterRole {

  /// <summary>One of the general-purpose registers 0 to 30.</summary>
  General,

  /// <summary>Register 31 as the stack pointer <c>sp</c>/<c>wsp</c>.</summary>
  StackPointer,

  /// <summary>Register 31 as the zero register <c>xzr</c>/<c>wzr</c>: it reads as zero and discards a write.</summary>
  Zero

}

/// <summary>The shift of a shifted-register operand.</summary>
public enum A64Shift {

  /// <summary>Logical shift left.</summary>
  Lsl,

  /// <summary>Logical shift right.</summary>
  Lsr,

  /// <summary>Arithmetic shift right.</summary>
  Asr,

  /// <summary>Rotate right; only the logical instructions accept it.</summary>
  Ror

}

/// <summary>The extension of an extended-register operand, in the order of its <c>option</c> field.</summary>
public enum A64Extend {

  /// <summary>Zero-extend the low byte.</summary>
  Uxtb,

  /// <summary>Zero-extend the low halfword.</summary>
  Uxth,

  /// <summary>Zero-extend the low word.</summary>
  Uxtw,

  /// <summary>The whole register (written <c>lsl</c> where it is the preferred form).</summary>
  Uxtx,

  /// <summary>Sign-extend the low byte.</summary>
  Sxtb,

  /// <summary>Sign-extend the low halfword.</summary>
  Sxth,

  /// <summary>Sign-extend the low word.</summary>
  Sxtw,

  /// <summary>The whole register, signed.</summary>
  Sxtx

}

/// <summary>How a load or store forms its address.</summary>
public enum AddressMode {

  /// <summary>Base plus a scaled unsigned offset (single registers) or a scaled signed offset (pairs); the base is not written.</summary>
  Offset,

  /// <summary>Base plus a signed offset, written back to the base before the access.</summary>
  PreIndex,

  /// <summary>The base, which is then advanced by a signed offset.</summary>
  PostIndex,

  /// <summary>Base plus an unscaled signed 9-bit offset (<c>LDUR</c>, <c>STUR</c>).</summary>
  Unscaled,

  /// <summary>Base plus an unscaled signed 9-bit offset, accessed with EL0 permissions (<c>LDTR</c>, <c>STTR</c>).</summary>
  Unprivileged,

  /// <summary>Base plus an index register, extended and optionally shifted by the access size.</summary>
  RegisterOffset,

  /// <summary>The program counter plus a signed word offset (<c>LDR</c> literal).</summary>
  Literal

}

/// <summary>An operand of a decoded A64 instruction, with register 31 resolved and every immediate expanded.</summary>
public abstract record A64Operand {

  private A64Operand() { }

  /// <summary>A register: number 0 to 31 and what 31 means at this position.</summary>
  /// <param name="Number">The register number.</param>
  /// <param name="Role">General for 0 to 30; for 31 the stack pointer or the zero register.</param>
  public sealed record Register(int Number, RegisterRole Role) : A64Operand {

    /// <summary>The width read or written: 64 for an <c>X</c> register, 32 for a <c>W</c> register.</summary>
    public int Bits { get; init; } = 64;

  }

  /// <summary>An immediate, expanded to its 64-bit value (a logical immediate as its bit pattern, a shifted immediate after the shift).</summary>
  /// <param name="Value">The value.</param>
  public sealed record Immediate(ulong Value) : A64Operand;

  /// <summary>A register operand shifted by a constant; register 31 is the zero register.</summary>
  /// <param name="Rm">The register number.</param>
  /// <param name="Kind">The shift.</param>
  /// <param name="Amount">The shift amount.</param>
  public sealed record Shifted(int Rm, A64Shift Kind, int Amount) : A64Operand {

    /// <summary>The width of the register: 64 or 32.</summary>
    public int Bits { get; init; } = 64;

  }

  /// <summary>A register operand extended and then shifted left; register 31 is the zero register.</summary>
  /// <param name="Rm">The register number.</param>
  /// <param name="Kind">The extension.</param>
  /// <param name="Shift">The left shift after the extension, 0 to 4.</param>
  public sealed record Extended(int Rm, A64Extend Kind, int Shift) : A64Operand {

    /// <summary>The width of the register read: 64 for <c>uxtx</c>/<c>sxtx</c>, 32 otherwise.</summary>
    public int Bits { get; init; } = 32;

  }

  /// <summary>A memory address: a base register, an offset and the addressing mode.</summary>
  /// <param name="Rn">The base register, 31 being the stack pointer; <see cref="ProgramCounter"/> for a literal.</param>
  /// <param name="Offset">An <see cref="Immediate"/> holding the signed byte offset as two's complement, an <see cref="Extended"/> index, a <see cref="Label"/> for a literal, or <see langword="null"/>.</param>
  /// <param name="Mode">The addressing mode.</param>
  public sealed record Memory(int Rn, A64Operand? Offset, AddressMode Mode) : A64Operand {

    /// <summary>The base number of a literal address: the program counter.</summary>
    public const int ProgramCounter = 32;

    /// <summary>The number of bytes accessed per register.</summary>
    public int Size { get; init; }

  }

  /// <summary>An absolute target address, computed from the instruction's own address and wrapped modulo 2^64.</summary>
  /// <param name="Target">The address.</param>
  public sealed record Label(ulong Target) : A64Operand;

  /// <summary>The flag values a conditional compare sets when its condition fails: N, Z, C, V from bit 3 to bit 0.</summary>
  /// <param name="Value">The four bits.</param>
  public sealed record NzcvImmediate(int Value) : A64Operand;

}
