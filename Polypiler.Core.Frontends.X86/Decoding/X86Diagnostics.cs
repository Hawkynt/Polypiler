namespace Polypiler.Core.Frontends.X86;

internal static class X86Diagnostics {

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Invalid = new("PLY3700", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "bytes {0} at {1} are not a defined x86 instruction in mode {2}", "isa.x86.invalid");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Truncated = new("PLY3701", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "instruction at {0} is truncated after {1} byte(s)", "isa.x86.truncated");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Length = new("PLY3702", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "instruction at {0} exceeds 15 bytes", "isa.x86.length");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Opaque = new("PLY3703", DiagnosticSeverity.Warning, null,
    "'{0}' at {1} belongs to group '{2}', which is decoded but not lifted; it is kept as an opaque instruction", "isa.x86.opaque");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor Mode = new("PLY3704", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "mode '{0}' is not a mode of ISA 'x86'", "isa.x86.mode");

  [Diagnostic]
  internal static readonly DiagnosticDescriptor FeatureRequired = new("PLY3705", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "'{0}' at {1} requires CPU feature '{2}', which the profile does not enable", "isa.x86.feature");

  internal static readonly DiagnosticDescriptor UnknownFeature = new(FeatureRequired.Code, FeatureRequired.Severity, FeatureRequired.ExitCode,
    "'{0}' is not an x86 CPU feature known to the decoder (known: {1})", FeatureRequired.Rule);

  internal static readonly DiagnosticDescriptor WrongMode = new(Mode.Code, Mode.Severity, Mode.ExitCode,
    "'{0}' is not valid in mode {1}", Mode.Rule);

}
