namespace Polypiler.Core.Frontends.Arm32.Decoding;

/// <summary>The diagnostics of the ARM decoder (#920), <c>PLY3800</c>–<c>PLY3805</c>.</summary>
internal static class ArmDiagnostics {

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Undefined = new("PLY3800", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "word {0} at {1} is not a defined {2} instruction", "isa.arm32.undefined");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Truncated = new("PLY3801", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "instruction at {0} is truncated ({1} of {2} byte(s))", "isa.arm32.truncated");

  internal static readonly DiagnosticDescriptor Misaligned = new(Truncated.Code, Truncated.Severity, Truncated.ExitCode,
    "address {0} is not aligned to {1} for mode {2}", Truncated.Rule);

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Opaque = new("PLY3802", DiagnosticSeverity.Warning, null,
    "'{0}' at {1} belongs to group '{2}', which is decoded but not lifted; it is kept as an opaque instruction", "isa.arm32.opaque");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Unpredictable = new("PLY3803", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "word {0} at {1} is UNPREDICTABLE ({2})", "isa.arm32.unpredictable");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Mode = new("PLY3804", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "mode '{0}' or byte order '{1}' is not supported for ISA 'arm32'", "isa.arm32.mode");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor FeatureRequired = new("PLY3805", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "'{0}' at {1} requires CPU feature '{2}'", "isa.arm32.feature");

}
