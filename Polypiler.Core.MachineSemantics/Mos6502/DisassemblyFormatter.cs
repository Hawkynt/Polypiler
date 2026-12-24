using System;
using System.Globalization;
using System.Linq;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>
/// The text form of a decoded 6502 instruction (#1018): <c>C004  71 FB     ADC ($FB),Y</c> — the address in four
/// hex digits, two blanks, the bytes padded to eight columns, two blanks, the mnemonic and the operand.
/// </summary>
public static class DisassemblyFormatter {

  /// <summary>The whole line of an instruction.</summary>
  /// <param name="instruction">The instruction.</param>
  /// <param name="source">The bytes it was decoded from.</param>
  /// <returns>The line.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
  public static string Format(Mos6502Instruction instruction, IMachineCodeSource source) {
    ArgumentNullException.ThrowIfNull(source);
    var bytes = string.Join(' ', Enumerable.Range(0, instruction.Length)
      .Select(offset => source.ByteAt(unchecked((ushort)(instruction.Address + offset)))!.Value.ToString("X2", CultureInfo.InvariantCulture)));
    return $"{instruction.Address:X4}  {bytes,-8}  {Operation(instruction)}";
  }

  /// <summary>The mnemonic and the operand: <c>ADC ($FB),Y</c>, <c>ASL A</c>, <c>BNE $C003</c>, <c>RTS</c>; for the 65C02 (#1029) also <c>LDA ($10)</c>, <c>JMP ($2000,X)</c>, <c>RMB3 $10</c>, <c>BBR0 $10,$C008</c>.</summary>
  /// <param name="instruction">The instruction.</param>
  /// <returns>The text.</returns>
  public static string Operation(Mos6502Instruction instruction) {
    var operand = instruction.Mode switch {
      AddressingMode.Implied => "",
      AddressingMode.Accumulator => "A",
      AddressingMode.Immediate => $"#${instruction.Operand:X2}",
      AddressingMode.ZeroPage => $"${instruction.Operand:X2}",
      AddressingMode.ZeroPageX => $"${instruction.Operand:X2},X",
      AddressingMode.ZeroPageY => $"${instruction.Operand:X2},Y",
      AddressingMode.Absolute => $"${instruction.Operand:X4}",
      AddressingMode.AbsoluteX => $"${instruction.Operand:X4},X",
      AddressingMode.AbsoluteY => $"${instruction.Operand:X4},Y",
      AddressingMode.Indirect => $"(${instruction.Operand:X4})",
      AddressingMode.IndexedIndirectX => $"(${instruction.Operand:X2},X)",
      AddressingMode.IndirectIndexedY => $"(${instruction.Operand:X2}),Y",
      AddressingMode.ZeroPageIndirect => $"(${instruction.Operand:X2})",
      AddressingMode.AbsoluteIndexedIndirect => $"(${instruction.Operand:X4},X)",
      AddressingMode.ZeroPageRelative => $"${instruction.Operand:X2},${instruction.BranchTarget:X4}",
      _ => $"${instruction.BranchTarget:X4}"
    };
    var mnemonic = instruction.BitIndex is { } bit ? $"{instruction.Mnemonic}{bit}" : instruction.Mnemonic.ToString();
    return operand.Length == 0 ? mnemonic : $"{mnemonic} {operand}";
  }

}
