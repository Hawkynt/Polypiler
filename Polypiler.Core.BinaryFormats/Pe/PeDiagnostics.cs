namespace Polypiler.Core.BinaryFormats.Pe;

internal static class PeDiagnostics {

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Incomplete = new("PLY4064", DiagnosticSeverity.Error, ExitCode.EnvironmentError,
    "'{0}' is not a complete PE/COFF file: {1}", "machine.pe.incomplete");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Unsupported = new("PLY4065", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "PE/COFF {0} '{1}' is not supported", "machine.pe.unsupported");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Corrupt = new("PLY4066", DiagnosticSeverity.Error, ExitCode.EnvironmentError,
    "PE structure is corrupt: {0}", "machine.pe.corrupt");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor UnsupportedRelocation = new("PLY4067", DiagnosticSeverity.Warning, null,
    "relocation type {0} at {1} is not supported; code that depends on it cannot be translated standalone", "machine.pe.relocation");

}

internal sealed class PeCorruption(string detail) : System.Exception(detail);
