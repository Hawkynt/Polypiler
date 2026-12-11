namespace Polypiler.Core.Backends.Mos6502.Assembly;

/// <summary>
/// The diagnostics of the 6502 assembler (#1019), <c>PLY3430</c>–<c>PLY3433</c> of the 65xx block in
/// <c>spec/diagnostics.yaml</c>. They are backend defects, not user errors, so their exit is <see cref="ExitCode.InternalError"/>.
/// </summary>
public static class Mos6502AssemblerDiagnostics {

  /// <summary><c>PLY3430</c>: an instruction the chip does not have. Arguments: the mnemonic, the mode.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NoSuchMode = new("PLY3430", DiagnosticSeverity.Error, ExitCode.InternalError, "{0} has no {1} addressing mode", "mos6502.encode.mode");

  /// <summary><c>PLY3431</c>: an operand outside the range of its field. Arguments: the operand, the mode.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor OutOfRange = new("PLY3431", DiagnosticSeverity.Error, ExitCode.InternalError, "operand {0} does not fit {1}", "mos6502.encode.range");

  /// <summary><c>PLY3432</c>: a label used but never defined. Argument: the label.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Undefined = new("PLY3432", DiagnosticSeverity.Error, ExitCode.InternalError, "label '{0}' is not defined", "mos6502.encode.undefined");

  /// <summary><c>PLY3433</c>: a label defined twice. Argument: the label.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Duplicate = new("PLY3433", DiagnosticSeverity.Error, ExitCode.InternalError, "label '{0}' is defined twice", "mos6502.encode.duplicate");

}
