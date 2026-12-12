using System;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>
/// A format some of whose encodings are no value: a VAX reserved operand, an x87 unnormal. A constant
/// of such an encoding is refused when the module is verified; an operand loaded at run time traps.
/// </summary>
public interface ICheckedFloatFormat : IFloatFormat {

  /// <summary>The diagnostic of a constant the format refuses, or <see langword="null"/> for a value.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns>The diagnostic.</returns>
  Diagnostic? CheckConstant(UInt128 bits);

  /// <summary>The trap an operand of the encoding raises at run time, or <see langword="null"/> for a value.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns>The trap label, such as <c>InvalidOperation</c>.</returns>
  string? OperandTrap(UInt128 bits);

}
