namespace Polypiler.Core.BinaryFormats.Dos;

/// <summary>Diagnostics emitted while reading DOS MZ executables.</summary>
internal static class MzDiagnostics {

  /// <summary><c>PLY3640</c>: malformed or unsupported DOS MZ header or container extent. Argument: the reason.</summary>
  [Diagnostic]
  internal static readonly DiagnosticDescriptor InvalidHeader = new("PLY3640", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "MZ header: {0}", "dos.mz.header");

  /// <summary><c>PLY3641</c>: a relocation target word lies outside the declared load module. Arguments: index, segment, offset.</summary>
  [Diagnostic]
  internal static readonly DiagnosticDescriptor InvalidRelocation = new("PLY3641", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "relocation {0} at {1:X4}:{2:X4} lies outside the load module", "dos.mz.relocation");

  /// <summary><c>PLY3644</c>: a PE, NE, LE or LX executable with a DOS stub passed to the MZ reader. Arguments: file name, secondary format.</summary>
  [Diagnostic]
  internal static readonly DiagnosticDescriptor ExtendedFormat = new("PLY3644", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "'{0}' is a {1} executable with a DOS stub; only the MZ format is supported", "dos.mz.extended");

  /// <summary><c>PLY3645</c>: trailing bytes follow the declared MZ load module and are preserved as an overlay. Argument: byte count.</summary>
  [Diagnostic]
  internal static readonly DiagnosticDescriptor OverlayPresent = new("PLY3645", DiagnosticSeverity.Warning, null,
    "{0} byte(s) follow the load module and are kept as an overlay", "dos.mz.overlay");

}
