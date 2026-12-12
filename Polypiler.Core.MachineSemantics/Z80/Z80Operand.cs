namespace Polypiler.Core.MachineSemantics.Z80;

/// <summary>The index register of an indexed operand.</summary>
public enum Z80IndexRegister {

  /// <summary><c>IX</c>, selected by the prefix <c>DD</c>.</summary>
  IX,

  /// <summary><c>IY</c>, selected by the prefix <c>FD</c>.</summary>
  IY

}

/// <summary>One operand of a decoded Z80 instruction (#1052); <see cref="Z80Formatter"/> writes it in Zilog syntax.</summary>
public abstract record Z80Operand {

  private Z80Operand() { }

  /// <summary>An 8-bit register: <c>A</c>, <c>B</c>, <c>C</c>, <c>D</c>, <c>E</c>, <c>H</c>, <c>L</c>, <c>I</c> or <c>R</c>.</summary>
  /// <param name="Name">The register.</param>
  public sealed record Reg8(string Name) : Z80Operand;

  /// <summary>A register pair or 16-bit register: <c>AF</c>, <c>AF'</c>, <c>BC</c>, <c>DE</c>, <c>HL</c>, <c>SP</c>, <c>IX</c> or <c>IY</c>.</summary>
  /// <param name="Name">The register.</param>
  public sealed record Reg16(string Name) : Z80Operand;

  /// <summary>An immediate byte, <c>n</c>.</summary>
  /// <param name="Value">The byte.</param>
  public sealed record Imm8(byte Value) : Z80Operand;

  /// <summary>
  /// An immediate word, <c>nn</c>: a value, or the address of <c>JP</c> and <c>CALL</c>; for <c>JR</c> and
  /// <c>DJNZ</c> the absolute target the offset leads to.
  /// </summary>
  /// <param name="Value">The word.</param>
  public sealed record Imm16(ushort Value) : Z80Operand;

  /// <summary>Memory addressed by a register pair: <c>(HL)</c>, <c>(BC)</c>, <c>(DE)</c>, <c>(SP)</c>, and <c>(IX)</c> or <c>(IY)</c> of <c>JP</c>.</summary>
  /// <param name="Register">The register pair.</param>
  public sealed record MemReg16(string Register) : Z80Operand;

  /// <summary>Memory at an index register plus a signed displacement, <c>(IX+d)</c>.</summary>
  /// <param name="Register">The index register.</param>
  /// <param name="Displacement">The displacement, -128 to 127.</param>
  public sealed record MemIndexed(Z80IndexRegister Register, sbyte Displacement) : Z80Operand;

  /// <summary>Memory at an absolute address, <c>(nn)</c>.</summary>
  /// <param name="Address">The address.</param>
  public sealed record MemAbs(ushort Address) : Z80Operand;

  /// <summary>The port of an immediate byte, <c>(n)</c>.</summary>
  /// <param name="Port">The port.</param>
  public sealed record Port8(byte Port) : Z80Operand;

  /// <summary>The port addressed by <c>C</c>, <c>(C)</c>.</summary>
  public sealed record PortC : Z80Operand;

  /// <summary>The condition of a jump, call or return: <c>NZ</c>, <c>Z</c>, <c>NC</c>, <c>C</c>, <c>PO</c>, <c>PE</c>, <c>P</c> or <c>M</c>.</summary>
  /// <param name="Name">The condition.</param>
  public sealed record Condition(string Name) : Z80Operand;

  /// <summary>The bit of <c>BIT</c>, <c>RES</c> and <c>SET</c>, 0 to 7.</summary>
  /// <param name="Bit">The bit.</param>
  public sealed record BitIndex(int Bit) : Z80Operand;

  /// <summary>The page-zero address of <c>RST</c>, a multiple of 8 up to <c>$38</c>.</summary>
  /// <param name="Address">The address.</param>
  public sealed record RstVector(byte Address) : Z80Operand;

  /// <summary>The interrupt mode of <c>IM</c>, 0 to 2.</summary>
  /// <param name="Mode">The mode.</param>
  public sealed record InterruptMode(int Mode) : Z80Operand;

}
