using System;
using System.Globalization;
using System.Linq;

namespace Polypiler.Core.MachineSemantics.Z80;

/// <summary>
/// The text form of a decoded Z80 instruction (#1052) in Zilog syntax: the upper-case mnemonic, a blank and the
/// operands separated by <c>,</c> without blanks; numbers as <c>$nn</c> and <c>$nnnn</c>, displacements as
/// <c>(IX+$05)</c> and <c>(IY-$03)</c>, and relative jumps with their absolute target: <c>LD (IY-$03),$2A</c>,
/// <c>DJNZ $8000</c>, <c>EX AF,AF'</c>.
/// </summary>
public static class Z80Formatter {

  /// <summary>The mnemonic and the operands of an instruction.</summary>
  /// <param name="instruction">The instruction.</param>
  /// <returns>The text.</returns>
  public static string Format(Z80Instruction instruction) {
    var operands = new[] { instruction.Op1, instruction.Op2 }.OfType<Z80Operand>().Select(Operand).ToArray();
    return operands.Length == 0 ? instruction.Mnemonic.ToString() : $"{instruction.Mnemonic} {string.Join(',', operands)}";
  }

  /// <summary>One operand in Zilog syntax.</summary>
  /// <param name="operand">The operand.</param>
  /// <returns>The text.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="operand"/> is null.</exception>
  public static string Operand(Z80Operand operand) {
    ArgumentNullException.ThrowIfNull(operand);
    return operand switch {
      Z80Operand.Reg8 register => register.Name,
      Z80Operand.Reg16 pair => pair.Name,
      Z80Operand.Imm8 value => Hex(value.Value, 2),
      Z80Operand.Imm16 value => Hex(value.Value, 4),
      Z80Operand.MemReg16 memory => $"({memory.Register})",
      Z80Operand.MemIndexed memory => $"({memory.Register}{(memory.Displacement < 0 ? '-' : '+')}{Hex(Math.Abs((int)memory.Displacement), 2)})",
      Z80Operand.MemAbs memory => $"({Hex(memory.Address, 4)})",
      Z80Operand.Port8 port => $"({Hex(port.Port, 2)})",
      Z80Operand.PortC => "(C)",
      Z80Operand.Condition condition => condition.Name,
      Z80Operand.BitIndex bit => bit.Bit.ToString(CultureInfo.InvariantCulture),
      Z80Operand.RstVector vector => Hex(vector.Address, 2),
      _ => ((Z80Operand.InterruptMode)operand).Mode.ToString(CultureInfo.InvariantCulture)
    };
  }

  private static string Hex(int value, int digits) => "$" + value.ToString("X" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

}
