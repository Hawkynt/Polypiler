using System;
using System.Linq;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.DosCom;

/// <summary>
/// Emits the declared process status of a module as a DOS COM program for the plain 8086 (#1652):
/// <c>MOV AX,4Cxxh</c> and <c>INT 21h</c>, which ends the process with the status in <c>AL</c>
/// (MS-DOS Encyclopedia, Interrupt 21H Function 4CH). The program loads at PSP:0100h and has no
/// header and no relocation. Only an entry of no parameters whose whole body returns one literal
/// <c>i32</c> from 0 to 255 is inside the profile; anything else is refused and no artifact is made.
/// </summary>
public static class DosComExitEmitter {

  /// <summary>The path of the one artifact.</summary>
  public const string Artifact = "program.com";

  /// <summary>The largest status DOS function 4Ch reports through <c>ERRORLEVEL</c>.</summary>
  public const int MaxStatus = 0xff;

  // MOV reg16,imm16 is o16 B8+r iw and INT imm8 is CD ib (NASM x86/insns.dat, THIRD-PARTY-NOTICE.NASM.txt); AX is register 0.
  private const byte _moveAxImmediate = 0xb8;
  private const byte _interrupt = 0xcd;
  private const byte _dosVector = 0x21;
  private const byte _terminate = 0x4c;

  [Diagnostic]
  private static readonly DiagnosticDescriptor _unsupported = new("PLY3648", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "entry '{0}': {1}; the DOS COM exit profile emits only a parameterless entry that returns one i32 literal from 0 to 255", "x86.dos.exit-emit");

  /// <summary>The descriptor of <c>PLY3648</c>.</summary>
  public static DiagnosticDescriptor Unsupported => _unsupported;

  /// <summary>Verifies a module and emits its entry as a COM program.</summary>
  /// <param name="module">The module.</param>
  /// <param name="entryName">The name of the entry, as the module names its function.</param>
  /// <returns>
  /// One binary <see cref="GeneratedFile"/> <see cref="Artifact"/> of the five bytes <c>B8 xx 4C CD 21</c>;
  /// or the verifier's diagnostics, or <c>PLY3648</c> for an entry that is absent or outside the profile.
  /// </returns>
  /// <exception cref="ArgumentNullException">The module or the entry name was null.</exception>
  public static BinaryResult<GeneratedFile> Emit(IrModule module, string entryName) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(entryName);
    var verified = IrVerifier.Verify(module);
    if (verified.Count > 0)
      return BinaryResult<GeneratedFile>.Failure([.. verified]);

    if (Status(module, entryName) is { } refusal)
      return BinaryResult<GeneratedFile>.Failure(Diagnostic.Create(_unsupported, null, entryName, refusal));

    var status = (byte)((IrConst)((IrReturn)module.Functions.Single(function => function.Name == entryName).Body.Statements[0]).Value!).Value;
    return BinaryResult<GeneratedFile>.Success(new GeneratedFile(Artifact, "") { BinaryContent = Program(status) });
  }

  /// <summary>The five bytes that end a COM process with a status.</summary>
  /// <param name="status">The status.</param>
  /// <returns><c>B8 status 4C CD 21</c>.</returns>
  public static byte[] Program(byte status) => [_moveAxImmediate, status, _terminate, _interrupt, _dosVector];

  /// <summary>Why an entry is outside the profile, or <see langword="null"/> when it is inside.</summary>
  private static string? Status(IrModule module, string entryName) {
    var entry = module.Functions.FirstOrDefault(function => function.Name == entryName);
    if (entry is null)
      return "the module has no such function";
    if (module.Initializer is not null)
      return $"the module initializer '{module.Initializer}' runs before it";
    if (entry.Parameters.Count > 0)
      return $"it takes {entry.Parameters.Count} parameter(s)";
    if (entry.ReturnType != IrType.I32)
      return $"it returns {entry.ReturnType}, not i32";
    if (entry.Body.Statements is not [IrReturn { Value: IrConst literal }])
      return "its body is not one return of a literal";
    if (literal.Value is < 0 or > MaxStatus)
      return $"the status {literal.Value} is outside 0 to {MaxStatus}";
    return null;
  }

}
