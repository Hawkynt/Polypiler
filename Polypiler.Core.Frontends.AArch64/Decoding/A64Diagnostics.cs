namespace Polypiler.Core.Frontends.AArch64.Decoding;

internal static class A64Diagnostics {

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Unallocated = new("PLY3850", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "word {0} at {1} is not an allocated A64 instruction", "isa.aarch64.unallocated");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Truncated = new("PLY3851", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "instruction at {0} is truncated ({1} of 4 byte(s))", "isa.aarch64.truncated");

  internal static readonly DiagnosticDescriptor Misaligned = new(Truncated.Code, Truncated.Severity, Truncated.ExitCode,
    "address {0} is not aligned to 4", Truncated.Rule);

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Opaque = new("PLY3852", DiagnosticSeverity.Warning, null,
    "'{0}' at {1} belongs to group '{2}', which is decoded but not lifted; it is kept as an opaque instruction", "isa.aarch64.opaque");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor FeatureRequired = new("PLY3853", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "'{0}' at {1} requires CPU feature '{2}'", "isa.aarch64.feature");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Mode = new("PLY3854", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "mode '{0}' or byte order '{1}' is not supported for ISA 'aarch64'", "isa.aarch64.mode");

}
