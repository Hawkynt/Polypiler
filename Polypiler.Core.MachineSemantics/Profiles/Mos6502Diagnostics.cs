namespace Polypiler.Core.MachineSemantics.Profiles;

/// <summary>
/// The diagnostics of 6502 machine profiles and image loading (#1024) of the instruction decoders (#1018, #1029) and of the instruction semantics (#1027), as <c>spec/diagnostics.yaml</c>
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

  /// <summary><c>PLY3410</c>: a byte value that is no documented NMOS 6502 opcode. Arguments: the address, the byte.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UndocumentedOpcode = new("PLY3410", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "${0:X4}: opcode ${1:X2} is not a documented NMOS 6502 instruction", "mos6502.decode.undocumented");

  /// <summary><c>PLY3411</c>: an instruction whose operand bytes are not all in the image. Arguments: the address, the mnemonic, the operand bytes needed, those available.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TruncatedInstruction = new("PLY3411", DiagnosticSeverity.Error, ExitCode.InvalidSource, "${0:X4}: {1} needs {2} operand byte(s), {3} available", "mos6502.decode.truncated");

  /// <summary><c>PLY3412</c>: a decode request at an address without a byte. Argument: the address.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NoByte = new("PLY3412", DiagnosticSeverity.Error, ExitCode.InvalidSource, "${0:X4}: no byte to decode", "mos6502.decode.no-byte");

  /// <summary><c>PLY3415</c>: an instruction the semantics in use do not expand. Arguments: the address, the mnemonic.</summary>
  /// <summary><c>PLY3460</c> (warning): an opcode a 65C02 data sheet reserves, decoded as a <c>NOP</c> of its defined length (#1029). Arguments: the address, the opcode, the length, the CPU.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ReservedOpcode = new("PLY3460", DiagnosticSeverity.Warning, null, "${0:X4}: opcode ${1:X2} is a reserved {2}-byte NOP on {3}", "wdc65c02.decode.reserved");

  [Diagnostic]
  public static readonly DiagnosticDescriptor NoSemantics = new("PLY3415", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "${0:X4}: {1} has no semantics in this profile", "mos6502.semantics.unsupported");

}
