namespace Polypiler.Core.Verification.Emulators;

/// <summary>The diagnostics of the x86 user-mode emulator oracle (#941), as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class X86OracleDiagnostics {

  /// <summary>
  /// <c>PLY3730</c>: the projection observes what a user-mode run cannot report - device events, memory
  /// writes as events, cycles, instruction counts, or a register outside the general registers.
  /// Arguments: the fixture, what it observes.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unobservable = new("PLY3730", DiagnosticSeverity.Error, ExitCode.OracleFailure, "fixture '{0}' observes {1}, which the x86 user-mode oracle cannot report", "isa.x86.oracle.observable");

  /// <summary>
  /// <c>PLY3731</c>: a vector places or observes memory where the harness cannot map it - below the
  /// lowest mappable address, over the harness or over the code under test. Arguments: the fixture, the
  /// first and the last address, why.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unplaceable = new("PLY3731", DiagnosticSeverity.Error, ExitCode.OracleFailure, "fixture '{0}' places memory at {1}..{2}, which is not available to the harness ({3})", "isa.x86.oracle.memory");

  /// <summary>
  /// <c>PLY3732</c>: the native cross-check of an x86 Linux host printed another capture or ended
  /// another way than the emulator. Arguments: the fixture, the vector, the difference.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NativeDiffers = new("PLY3732", DiagnosticSeverity.Error, ExitCode.OracleFailure, "native and emulated runs of '{0}' vector '{1}' differ: {2}", "isa.x86.oracle.native");

}
