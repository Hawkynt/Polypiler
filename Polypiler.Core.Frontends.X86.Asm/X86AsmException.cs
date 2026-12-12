using System;
using Polypiler.Core.Frontends.X86.Asm.Syntax;

namespace Polypiler.Core.Frontends.X86.Asm;

/// <summary>The refusal of a text: its diagnostic, where it stands, and the line NASM reports it at.</summary>
public sealed class X86AsmException : Exception {

  /// <summary>Creates the refusal.</summary>
  /// <param name="descriptor">The diagnostic.</param>
  /// <param name="at">Where the offending token stands.</param>
  /// <param name="oracleLine">The first physical line of its logical line, where NASM reports it.</param>
  /// <param name="arguments">The arguments of the diagnostic's message.</param>
  public X86AsmException(DiagnosticDescriptor descriptor, AsmPosition at, int oracleLine, params object[] arguments)
    : base(AsmDiagnostics.Format(descriptor ?? throw new ArgumentNullException(nameof(descriptor)), arguments)) {
    this.Descriptor = descriptor;
    this.At = at;
    this.OracleLine = oracleLine;
  }

  /// <summary>The diagnostic.</summary>
  public DiagnosticDescriptor Descriptor { get; }

  /// <summary>Its code.</summary>
  public string Code => this.Descriptor.Code;

  /// <summary>Where the offending token stands.</summary>
  public AsmPosition At { get; }

  /// <summary>The line NASM reports the error at: the first physical line of the logical line.</summary>
  public int OracleLine { get; }

  /// <summary>The diagnostic of a file.</summary>
  /// <param name="file">The file.</param>
  public Diagnostic ToDiagnostic(string? file) => this.Descriptor.At(this.Message, file, this.At.Line, this.At.Column);

}
