using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.BinaryFormats.Elf;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Core.Frontends.Elf;

/// <summary>The lifted module, or the diagnostics of a refused executable.</summary>
/// <param name="Module">The recovered typed functions when the import succeeds.</param>
/// <param name="Diagnostics">The loader or recovery problems, if any.</param>
public sealed record ElfScalarImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// Recovers a bounded Int32 function from a static ELF executable: System V x86-64 from ELF64, and Linux i386 cdecl
/// from ELF32 (#1654) through an <see cref="IProtected32Decoder"/>.
/// </summary>
public static class ElfScalarFrontend {

  /// <summary>An invalid or truncated x86-64 instruction in a selected function.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InvalidInstruction = new("PLY4090", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "invalid x86-64 instruction in '{0}' at {1}", "machine.elf.scalar.instruction");

  /// <summary>A file, instruction or native dataflow outside the supported scalar contract.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY4091", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "ELF scalar recovery of '{0}' cannot continue: {1}", "machine.elf.scalar.contract");

  private const int FunctionLimit = 32;
  private const int FunctionSizeLimit = 512;

  /// <summary>Lifts the selected function and its reachable direct calls without executing the file.</summary>
  /// <param name="fileName">The file name for diagnostics.</param>
  /// <param name="file">The original ELF bytes.</param>
  /// <param name="export">The exact, parameterless ELF symbol to export as Run.</param>
  /// <returns>The module or a refusal.</returns>
  public static ElfScalarImportResult Import(string fileName, ReadOnlyMemory<byte> file, string export) => Import(fileName, file, export, null);

  /// <summary>Lifts the selected function and its reachable direct calls without executing the file.</summary>
  /// <param name="fileName">The file name for diagnostics.</param>
  /// <param name="file">The original ELF bytes.</param>
  /// <param name="export">The exact, parameterless ELF symbol to export as Run.</param>
  /// <param name="protected32">The x86 decoder of an i386 image; without it an i386 image is refused.</param>
  /// <returns>The module or a refusal.</returns>
  public static ElfScalarImportResult Import(string fileName, ReadOnlyMemory<byte> file, string export, IProtected32Decoder? protected32) {
    ArgumentNullException.ThrowIfNull(fileName);
    ArgumentNullException.ThrowIfNull(export);

    var loaded = new ElfCodec().Read(file, null, fileName);
    if (!loaded.Succeeded)
      return new(null, loaded.Problems);

    var imported = ImportImage(fileName, loaded.Value, export, protected32);
    return loaded.Problems.IsEmpty ? imported : imported with { Diagnostics = [.. loaded.Problems, .. imported.Diagnostics] };
  }

  internal static ElfScalarImportResult ImportImage(string fileName, BinaryImage image, string export, IProtected32Decoder? protected32 = null) {
    try {
      var i386 = image is { Isa: "x86", Mode: "protected32", ByteOrder: ByteOrder.Little, ObjectType: "ET_EXEC" };
      if (!i386 && image is not { Isa: "x64", Mode: "long64", ByteOrder: ByteOrder.Little, ObjectType: "ET_EXEC" })
        throw Refuse("expected a little-endian System V x86-64 or Linux i386 ET_EXEC image");
      if (i386 && protected32 is null)
        throw Refuse("no protected32 x86 decoder is available for the i386 image");
      if (image.RequiresRuntimeLoader)
        throw Refuse("dynamic loading is outside the scalar profile");
      if (!image.Imports.IsEmpty)
        throw Refuse("the selected profile requires an executable without imports");

      return new(new ImageLifter(image, i386 ? protected32 : null).Lift(export), []);
    } catch (ElfLiftFailure failure) {
      return new(null, failure.Decoded.IsDefaultOrEmpty
        ? [Diagnostic.Create(failure.Descriptor!, null, fileName, failure.Message)]
        : [.. failure.Decoded.Select(diagnostic => diagnostic with { File = fileName })]);
    }
  }

  internal static ElfLiftFailure Refuse(string detail) => new(Unsupported, detail);

  internal static ElfLiftFailure Refuse(ulong address, string detail) => Refuse($"at 0x{address:X}: {detail}");

  private sealed class ImageLifter(BinaryImage image, IProtected32Decoder? protected32) {

    private readonly Dictionary<ulong, IrFunction> _lifted = [];
    private readonly HashSet<ulong> _active = [];

    public IrModule Lift(string export) {
      var entries = image.Symbols.Where(symbol => symbol.Name == export && symbol.Kind == SymbolKind.Function).Distinct().Take(2).ToArray();
      if (entries.Length != 1)
        throw Refuse($"expected one function symbol named '{export}'");

      this.LiftFunction(entries[0], entry: true);
      return new("RecoveredElf", this._lifted.Values.ToArray());
    }

    private IrFunction LiftCallee(ulong target) {
      var candidates = image.Symbols.Where(symbol => symbol.Address == target && symbol.Kind == SymbolKind.Function).Distinct().Take(2).ToArray();
      if (candidates.Length != 1)
        throw Refuse(target, "call target does not name one local function");

      return this.LiftFunction(candidates[0], entry: false);
    }

    private IrFunction LiftFunction(ImageSymbol symbol, bool entry) {
      if (this._lifted.TryGetValue(symbol.Address, out var recovered))
        return recovered;
      if (this._active.Contains(symbol.Address))
        throw Refuse(symbol.Address, "recursive call");
      if (this._active.Count + this._lifted.Count >= FunctionLimit)
        throw Refuse(symbol.Address, $"the call chain exceeds {FunctionLimit} functions");
      if (symbol.Size is 0 or > FunctionSizeLimit || symbol.Address > ulong.MaxValue - symbol.Size)
        throw Refuse(symbol.Address, $"function symbol must have 1 through {FunctionSizeLimit} file bytes");

      var sections = image.Sections.Where(section => ContainsCode(section, symbol)).Take(2).ToArray();
      if (sections.Length != 1)
        throw Refuse(symbol.Address, "function does not lie in one file-backed read-only code section");
      if (image.Relocations.Any(relocation => relocation.Address >= symbol.Address && relocation.Address - symbol.Address < symbol.Size))
        throw Refuse(symbol.Address, "a relocation touches the selected function");

      var section = sections[0];
      var bytes = section.Bytes.Slice((int)(symbol.Address - section.Address), (int)symbol.Size);
      this._active.Add(symbol.Address);
      var name = entry ? "Run" : $"Function{symbol.Address:X}";
      var function = protected32 is null
        ? new X64RoutineLifter(name, entry, this.LiftCallee).Lift(symbol.Address, bytes)
        : new I386RoutineLifter(name, entry, this.LiftCallee).Lift(Decode(protected32, symbol.Address, bytes.Span));
      this._active.Remove(symbol.Address);
      this._lifted.Add(symbol.Address, function);
      return function;
    }

    // Decodes the symbol's bytes in order; an instruction may not reach past the symbol's end.
    private static List<Protected32Instruction> Decode(IProtected32Decoder decoder, ulong address, ReadOnlySpan<byte> bytes) {
      var instructions = new List<Protected32Instruction>();
      for (var offset = 0; offset < bytes.Length;) {
        var decoded = decoder.Decode(bytes[offset..], address + (ulong)offset);
        if (decoded.Instruction is not { } instruction)
          throw decoded.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            ? new ElfLiftFailure(decoded.Diagnostics)
            : Refuse(address + (ulong)offset, "the bytes do not decode to an instruction");
        if (instruction.Prefixed)
          throw Refuse(instruction.Address, "instruction prefix is outside the scalar profile");
        instructions.Add(instruction);
        offset += instruction.Length;
      }

      return instructions;
    }

    private static bool ContainsCode(ImageSection section, ImageSymbol symbol) {
      if (!section.IsMapped || !section.Executable || section.Writable || symbol.Address < section.Address)
        return false;
      var offset = symbol.Address - section.Address;
      var length = (ulong)section.Bytes.Length;
      return offset < length && symbol.Size <= length - offset;
    }

  }

}

internal sealed class ElfLiftFailure : Exception {

  public ElfLiftFailure(DiagnosticDescriptor descriptor, string detail) : base(detail) => this.Descriptor = descriptor;

  /// <summary>A failure the decoder diagnosed; its diagnostics are reported as they are, with the file.</summary>
  public ElfLiftFailure(System.Collections.Immutable.ImmutableArray<Diagnostic> decoded) : base(string.Join("; ", decoded)) => this.Decoded = decoded;

  public DiagnosticDescriptor? Descriptor { get; }

  public System.Collections.Immutable.ImmutableArray<Diagnostic> Decoded { get; }

}
