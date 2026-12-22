using System.Globalization;

namespace Polypiler.Core.Frontends.X86.Asm;

/// <summary>The diagnostics of the x86 assembler text frontend (#1684), <c>PLY3780</c>–<c>PLY3784</c>.</summary>
public static class AsmDiagnostics {

  /// <summary>The text is not assembler syntax: a malformed line, number, string or address, or a register its mode lacks.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Syntax = new("PLY3780", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "assembler syntax: {0}", "asm.x86.syntax");

  /// <summary>A construct of NASM's language outside the accepted subset, named.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Outside = new("PLY3781", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "assembler construct '{0}' is outside the accepted subset", "asm.x86.subset");

  /// <summary>A mnemonic the table does not list, named.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnknownMnemonic = new("PLY3782", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "'{0}' is not a known x86 mnemonic", "asm.x86.mnemonic");

  /// <summary>A symbol that is used and never defined, or defined twice.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Symbol = new("PLY3783", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "asm.x86.symbol");

  /// <summary>The text parsed, and loading it needs the assembly half of #912.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ParseOnly = new("PLY3784", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "'{0}' parsed as x86 assembler text ({1} line(s)); assembling it to machine code is not supported yet (#912)", "asm.x86.parse-only");

  internal static string Format(DiagnosticDescriptor descriptor, params object[] arguments)
    => string.Format(CultureInfo.InvariantCulture, descriptor.MessageFormat, arguments);

}
