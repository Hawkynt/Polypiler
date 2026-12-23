using System;
using System.Globalization;

namespace Polypiler.Core.MachineSemantics.X86.RealMode;

/// <summary>Formats decoded 8086 instructions in NDISASM's NASM syntax.</summary>
public static class NasmFormatter {

  /// <summary>Formats the mnemonic and explicit operands.</summary>
  /// <param name="instruction">An instruction from <see cref="X86RealModeDecoder"/>.</param>
  /// <returns>The instruction text.</returns>
  /// <exception cref="ArgumentException">The operands do not match the instruction family.</exception>
  public static string Format(X86Instruction instruction) => (instruction.Mnemonic, instruction.Op1, instruction.Op2) switch {
    (X86Mnemonic.Mov, X86Operand.Reg16 register, X86Operand.Imm16 immediate) =>
      string.Create(CultureInfo.InvariantCulture, $"mov {register.Register.ToString().ToLowerInvariant()},0x{immediate.Value:x}"),
    (X86Mnemonic.Int, X86Operand.Imm8 vector, null) => string.Create(CultureInfo.InvariantCulture, $"int byte 0x{vector.Value:x}"),
    (X86Mnemonic.Ret, null, null) => "ret",
    _ => throw new ArgumentException("invalid operands for the decoded 8086 instruction", nameof(instruction))
  };

}
