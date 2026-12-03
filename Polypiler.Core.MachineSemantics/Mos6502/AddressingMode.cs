namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>The 13 addressing modes of the NMOS 6502.</summary>
public enum AddressingMode {

  /// <summary>No operand: <c>RTS</c>.</summary>
  Implied,

  /// <summary>The accumulator: <c>ASL A</c>.</summary>
  Accumulator,

  /// <summary>A byte in the instruction: <c>LDA #$01</c>.</summary>
  Immediate,

  /// <summary>An address in page zero: <c>LDA $FB</c>.</summary>
  ZeroPage,

  /// <summary>A page-zero address plus X, wrapping within page zero: <c>LDA $FB,X</c>.</summary>
  ZeroPageX,

  /// <summary>A page-zero address plus Y, wrapping within page zero: <c>LDX $FB,Y</c>.</summary>
  ZeroPageY,

  /// <summary>A 16-bit address: <c>LDA $C000</c>.</summary>
  Absolute,

  /// <summary>A 16-bit address plus X: <c>LDA $C000,X</c>.</summary>
  AbsoluteX,

  /// <summary>A 16-bit address plus Y: <c>LDA $C000,Y</c>.</summary>
  AbsoluteY,

  /// <summary>The 16-bit address stored at a 16-bit address, for <c>JMP ($FFFC)</c> only.</summary>
  Indirect,

  /// <summary>The address stored at a page-zero address plus X: <c>LDA ($FB,X)</c>.</summary>
  IndexedIndirectX,

  /// <summary>The address stored at a page-zero address, plus Y: <c>LDA ($FB),Y</c>.</summary>
  IndirectIndexedY,

  /// <summary>A signed offset from the address after the instruction, for the eight branches.</summary>
  Relative

}
