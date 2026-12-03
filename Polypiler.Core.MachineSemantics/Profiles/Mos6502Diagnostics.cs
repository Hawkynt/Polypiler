namespace Polypiler.Core.MachineSemantics.Profiles;

/// <summary>
/// The diagnostics of 6502 machine profiles and image loading (#1024), as <c>spec/diagnostics.yaml</c>
/// registers them in the block <c>PLY3400</c>–<c>PLY3499</c> of the 65xx family.
/// </summary>
public static class Mos6502Diagnostics {

  /// <summary><c>PLY3400</c>: a machine profile that is malformed or does not fit its use. Arguments: the profile, the problem.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InvalidProfile = new("PLY3400", DiagnosticSeverity.Error, ExitCode.InvalidSource, "machine profile '{0}': {1}", "mos6502.profile");

  /// <summary><c>PLY3401</c>: a PRG whose header contradicts the profile. Arguments: the header's address, the profile's, as four hex digits.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor PrgAddressMismatch = new("PLY3401", DiagnosticSeverity.Error, ExitCode.InvalidSource, "PRG load address ${0} differs from profile load address ${1}", "mos6502.prg-address");

  /// <summary><c>PLY3402</c>: an image that is empty, truncated or leaves the address space, or an entry point outside it. Argument: the problem.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor OutsideImage = new("PLY3402", DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "mos6502.address-space");

  /// <summary><c>PLY3403</c>: a listing line the listing loader cannot take. Arguments: the line number, the problem.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InvalidListing = new("PLY3403", DiagnosticSeverity.Error, ExitCode.InvalidSource, "listing line {0}: {1}", "mos6502.listing");

  /// <summary><c>PLY3404</c>: a container format the 6502 loaders do not read. Argument: the format.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedContainer = new("PLY3404", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "container format '{0}' is not supported for mos6502", "mos6502.container");

}
