namespace Polypiler.Core.MachineSemantics.Z80;

/// <summary>The diagnostics of the Z80 decoder (#1052).</summary>
public static class Z80Diagnostics {

  /// <summary><c>PLY3501</c>: an encoding UM0080 does not document. Arguments: the address, the bytes of the encoding in hex.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Undocumented = new("PLY3501", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "${0:X4}: {1} is an undocumented Z80 encoding", "z80.decode.undocumented");

  /// <summary><c>PLY3502</c>: the bytes end inside an instruction. Arguments: the address, the bytes there are.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Truncated = new("PLY3502", DiagnosticSeverity.Error, ExitCode.InvalidSource, "${0:X4}: instruction is truncated after {1} byte(s)", "z80.decode.truncated");

  /// <summary><c>PLY3503</c>: a <c>DD</c> or <c>FD</c> prefix before a byte it has no documented effect on. Arguments: the address, the prefix, the byte.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor IneffectivePrefix = new("PLY3503", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "${0:X4}: prefix ${1:X2} has no documented effect on ${2:X2}", "z80.decode.prefix");

}
