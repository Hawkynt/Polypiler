using System;
using System.Collections.Immutable;
using System.IO;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.X86.RealMode;

namespace Polypiler.Core.Recovery.Dos;

/// <summary>
/// Recovers the exit status of a DOS COM process (#1651): from its entry at PSP:0100h, immediate word
/// moves to <c>AX</c> and then <c>INT 21h</c> with <c>AH = 4Ch</c>, which ends the process with the
/// status in <c>AL</c> (MS-DOS Encyclopedia, Interrupt 21H Function 4CH). The status becomes the
/// <c>i32</c> result of a function <c>exit_status</c> of no parameters. Bytes after the terminating
/// interrupt are never fetched; any other reachable effect is refused, and no partial module is made.
/// </summary>
public static class DosComExitRecovery {

  /// <summary>The name of the recovered function.</summary>
  public const string Function = "exit_status";

  private const ushort _entryOffset = 0x100;
  private const byte _dosVector = 0x21;
  private const byte _terminate = 0x4c;

  [Diagnostic]
  private static readonly DiagnosticDescriptor _unsupported = new("PLY3647", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "{0:X4}:{1:X4}: {2} is outside the DOS COM exit-status recovery profile", "x86.dos.exit-status");

  /// <summary>Loads the COM image a manifest names and recovers its exit status.</summary>
  /// <param name="manifest">The manifest; its container must be <c>com</c>, and every entry it declares the COM entry.</param>
  /// <returns>
  /// A module with the one function <see cref="Function"/>; or the loader's diagnostics, <c>PLY4057</c> for
  /// another container or an entry declared elsewhere than PSP:0100h, the decoder's <c>PLY3602</c> and
  /// <c>PLY3603</c>, and <c>PLY3647</c> for a reachable instruction outside the profile.
  /// </returns>
  /// <exception cref="ArgumentNullException">The manifest was null.</exception>
  public static BinaryResult<IrModule> Recover(BinaryManifest manifest) {
    ArgumentNullException.ThrowIfNull(manifest);
    if (manifest.Container != "com")
      return BinaryResult<IrModule>.Failure(Diagnostic.Create(BinaryDiagnostics.Contradicted, null, "container", manifest.Container ?? "(none)", "the DOS COM exit-status recovery", "com"));

    var loaded = ImageBuilder.Load(manifest);
    if (!loaded.Succeeded)
      return BinaryResult<IrModule>.Failure(loaded.Problems);

    var entry = loaded.Value!.Image.Entries[0];
    foreach (var declared in manifest.Entries)
      if (declared.Address != entry)
        return BinaryResult<IrModule>.Failure(Diagnostic.Create(BinaryDiagnostics.Contradicted, null, $"entry '{declared.Name}'", BinaryDiagnostics.Hex(declared.Address), "the DOS COM profile", BinaryDiagnostics.Hex(entry)));

    var segment = (ushort)((entry - _entryOffset) >> 4);
    return Walk(loaded.Value.Image, segment, Path.GetFileNameWithoutExtension(manifest.ImagePath).ToLowerInvariant());
  }

  private static BinaryResult<IrModule> Walk(BinaryImage image, ushort segment, string name) {
    var decoder = new X86RealModeDecoder();
    var problems = new DiagnosticBag();
    ushort? ax = null;
    var offset = _entryOffset;
    while (true) {
      if (decoder.Decode(image, segment, offset, problems) is not { } instruction)
        return BinaryResult<IrModule>.Failure([.. problems.Items]);

      switch (instruction) {
        case { Mnemonic: X86Mnemonic.Mov, Op1: X86Operand.Reg16 { Register: X86Register16.Ax }, Op2: X86Operand.Imm16 { Value: var value } }:
          ax = value;
          break;
        case { Mnemonic: X86Mnemonic.Int, Op1: X86Operand.Imm8 { Value: _dosVector } } when ax is { } word && word >> 8 == _terminate:
          return BinaryResult<IrModule>.Success(Module(name, (byte)word));
        case { Mnemonic: X86Mnemonic.Int, Op1: X86Operand.Imm8 { Value: _dosVector } }:
          return Refused(segment, offset, ax is { } known ? $"INT 21h function {known >> 8:X2}h" : "INT 21h with no known AX");
        case { Mnemonic: X86Mnemonic.Int, Op1: X86Operand.Imm8 { Value: var vector } }:
          return Refused(segment, offset, $"INT {vector:X2}h");
        case { Mnemonic: X86Mnemonic.Mov, Op1: X86Operand.Reg16 { Register: var register } }:
          return Refused(segment, offset, $"a move to {register.ToString().ToUpperInvariant()}");
        default:
          return Refused(segment, offset, "a near return");
      }

      offset = unchecked((ushort)(offset + instruction.Bytes.Length));
    }
  }

  private static IrModule Module(string name, byte status)
    => new(name, [new IrFunction(Function, true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, status))]))]);

  private static BinaryResult<IrModule> Refused(ushort segment, ushort offset, string construct)
    => BinaryResult<IrModule>.Failure(Diagnostic.Create(_unsupported, null, segment, offset, construct));

}
