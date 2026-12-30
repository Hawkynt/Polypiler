using System;
using System.Collections.Generic;
using System.IO;
using Polypiler.Core.Frontends.X86.Asm.Syntax;

namespace Polypiler.Core.Frontends.X86.Asm;

/// <summary>What reading an assembler text gave: the parsed file, or the diagnostics that refused it.</summary>
/// <param name="Listing">The parsed file, or <see langword="null"/> where it was refused.</param>
/// <param name="Diagnostics">The diagnostics.</param>
public sealed record X86AsmParseResult(AsmListing? Listing, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// The parse gate of x86 assembler text (#1684): a <c>.asm</c> or <c>.s</c> file is read as NASM
/// source, a <c>.lst</c> file as a NASM listing. Assembling the text to machine code and handing it
/// to the binary pipeline is #912's; until then <see cref="Import"/> refuses a file that parsed with
/// <c>PLY3784</c>, naming it.
/// </summary>
public static class X86AsmFrontend {

  /// <summary>Whether a file is read as a listing: its extension is <c>.lst</c>.</summary>
  /// <param name="file">The file name.</param>
  public static bool IsListing(string file) => string.Equals(Path.GetExtension(file), ".lst", StringComparison.OrdinalIgnoreCase);

  /// <summary>Parses a file: a source, or a listing by its extension.</summary>
  /// <param name="file">The file name, which the diagnostics carry.</param>
  /// <param name="text">The text.</param>
  /// <returns>The parsed file, or the diagnostic that refused it.</returns>
  public static X86AsmParseResult Parse(string file, string text) {
    ArgumentNullException.ThrowIfNull(file);
    try {
      return new(IsListing(file) ? X86AsmGrammarParser.ReadListing(text) : X86AsmGrammarParser.ReadSource(text), []);
    } catch (X86AsmException exception) {
      return new(null, [exception.ToDiagnostic(file)]);
    }
  }

  /// <summary>Reads a file for translation: a file that parses is refused with <c>PLY3784</c> until #912 assembles it.</summary>
  /// <param name="file">The file name.</param>
  /// <param name="text">The text.</param>
  /// <returns>The parsed file and the diagnostics; the import has no module yet.</returns>
  public static X86AsmParseResult Import(string file, string text) {
    var parsed = Parse(file, text);
    return parsed.Listing is not { } listing
      ? parsed
      : parsed with { Diagnostics = [AsmDiagnostics.ParseOnly.At(AsmDiagnostics.Format(AsmDiagnostics.ParseOnly, Path.GetFileName(file), listing.Lines.Count), file)] };
  }

}
