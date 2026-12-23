namespace Polypiler.Core.BinaryFormats.CbmBasic;

public static partial class CbmBasicDiagnostics {

  /// <summary><c>PLY3910</c>: a byte outside strings, remarks and data items that is no token of the dialect. Arguments: the line, the byte in hex, the dialect.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NotAToken = new("PLY3910", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "line {0}: byte ${1} is not a token of dialect '{2}'", "tokenized-basic.codec.token");

  /// <summary><c>PLY3911</c>: a character of statement text with no PETSCII code. Arguments: the line, the code point in hex.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NoPetscii = new("PLY3911", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "line {0}: character U+{1} has no PETSCII code", "tokenized-basic.codec.character");

  /// <summary><c>PLY3912</c>: an escape of statement text that is not <c>{$XX}</c> of a byte other than <c>00</c> or <c>{pi}</c>. Arguments: the line, the escape, why.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MalformedEscape = new("PLY3912", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "line {0}: malformed escape '{1}': {2}", "tokenized-basic.codec.escape");

  /// <summary><c>PLY3913</c>: a listing line that does not start with a line number from 0 to 63999. Argument: the line of the listing, counted from 1.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ListingLineNumber = new("PLY3913", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "listing line {0}: expected a line number from 0 to 63999", "tokenized-basic.codec.number");

}
