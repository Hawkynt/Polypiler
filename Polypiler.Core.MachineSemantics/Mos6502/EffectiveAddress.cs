using System;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>
/// The address an operand of a 6502 instruction names, as MachineIR (MCS6500 Microcomputer Family
/// Programming Manual, 1976, chapter on addressing). Page-zero indexing and the pointer fetches of
/// <c>(zp,X)</c> and <c>(zp),Y</c> stay inside page zero; absolute indexing wraps at 65536; the pointer of
/// <c>JMP (p)</c> is read from <c>p</c> and <c>(p &amp; 0xFF00) | ((p + 1) &amp; 0xFF)</c>, the NMOS defect.
/// Memory is read in the order of the bus: pointer low byte, pointer high byte.
/// </summary>
internal static class EffectiveAddress {

  /// <summary>The address of the operand of an instruction whose mode names memory.</summary>
  /// <param name="code">Where the MachineIR goes.</param>
  /// <param name="instruction">The instruction.</param>
  /// <returns>A <c>u16</c> value or immediate.</returns>
  /// <exception cref="ArgumentException">The mode names no memory: implied, accumulator, immediate or relative.</exception>
  public static MachineOperand Of(FragmentBuilder code, Mos6502Instruction instruction) {
    var operand = instruction.Operand;
    switch (instruction.Mode) {
      case AddressingMode.ZeroPage or AddressingMode.Absolute:
        return FragmentBuilder.Constant(operand);
      case AddressingMode.ZeroPageX or AddressingMode.ZeroPageY:
        var index = code.Read(instruction.Mode == AddressingMode.ZeroPageX ? Mos6502Semantics.X : Mos6502Semantics.Y);
        return code.Widen(code.Op(MachineOpcode.Add, MachineType.U8, FragmentBuilder.Constant(operand), index));
      case AddressingMode.AbsoluteX or AddressingMode.AbsoluteY:
        var wide = code.Widen(code.Read(instruction.Mode == AddressingMode.AbsoluteX ? Mos6502Semantics.X : Mos6502Semantics.Y));
        return code.Op(MachineOpcode.Add, MachineType.U16, FragmentBuilder.Constant(operand), wide);
      case AddressingMode.Indirect:
        var low = code.Load(FragmentBuilder.Constant(operand), MachineType.U8);
        var high = code.Load(FragmentBuilder.Constant((ulong)((operand & 0xFF00) | ((operand + 1) & 0x00FF))), MachineType.U8);
        return code.Word(low, high);
      case AddressingMode.IndexedIndirectX:
        var pointer = code.Op(MachineOpcode.Add, MachineType.U8, FragmentBuilder.Constant(operand), code.Read(Mos6502Semantics.X));
        var pointerLow = code.Load(code.Widen(pointer), MachineType.U8);
        var pointerHigh = code.Load(code.Widen(code.Op(MachineOpcode.Add, MachineType.U8, pointer, FragmentBuilder.Constant(1))), MachineType.U8);
        return code.Word(pointerLow, pointerHigh);
      case AddressingMode.IndirectIndexedY:
        var baseLow = code.Load(FragmentBuilder.Constant(operand), MachineType.U8);
        var baseHigh = code.Load(FragmentBuilder.Constant((ulong)((operand + 1) & 0xFF)), MachineType.U8);
        var based = code.Word(baseLow, baseHigh);
        return code.Op(MachineOpcode.Add, MachineType.U16, based, code.Widen(code.Read(Mos6502Semantics.Y)));
      default:
        throw new ArgumentException($"mode {instruction.Mode} names no memory", nameof(instruction));
    }
  }

}
