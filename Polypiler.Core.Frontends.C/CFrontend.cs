using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.C.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.C;

/// <summary>What parsing a C source produced: the tree, or the diagnostic of why there is none.</summary>
/// <param name="Tree">The translation unit, or <see langword="null"/> when the source is refused.</param>
/// <param name="Diagnostics">Why the source was refused; empty with a tree.</param>
public sealed record CParseResult(CNode? Tree, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>What importing a C source produced: a module, or the reasons there is none.</summary>
/// <param name="Module">The imported module, or <see langword="null"/> when there are diagnostics.</param>
/// <param name="Diagnostics">Why the source was refused.</param>
public sealed record CImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// The C frontend, its syntax layer so far: the source is parsed as C17 by the frontend's own lexer and
/// the parser generated from the grammar of ISO/IEC 9899:2018 (<see cref="CGrammarParser"/>), without
/// clang or libclang installed. What clang refuses with <c>-std=c17 -fsyntax-only</c> is refused with
/// <see cref="SyntaxError"/> at clang's place; what clang takes and the grammar does not - a C23
/// spelling, a GNU extension, a preprocessor directive other than <c>#include</c>, <c>#pragma</c> and
/// <c>#line</c>, a K&amp;R definition, <c>_Complex</c> - with <see cref="UnsupportedConstruct"/>,
/// naming it. Lowering to the IR comes with the FE-C issues: until then an import refuses every source
/// that parses with <see cref="UnsupportedConstruct"/>, naming the lowering.
/// </summary>
public static class CFrontend {

  /// <summary>The code for a source that clang refuses.</summary>
  public const string SyntaxError = "PLY1300";

  /// <summary>The code for C outside the subset the frontend reads.</summary>
  public const string UnsupportedConstruct = "PLY1301";

  /// <summary>The descriptor of <see cref="SyntaxError"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SyntaxErrorDescriptor = new(SyntaxError, DiagnosticSeverity.Error, ExitCode.InvalidSource, "C syntax error: {0}", "c.syntax");

  /// <summary>The descriptor of <see cref="UnsupportedConstruct"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedConstructDescriptor = new(UnsupportedConstruct, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "C construct not supported: {0}", "c.subset");

  /// <summary>Parses a translation unit.</summary>
  /// <param name="file">The file name, for the diagnostics.</param>
  /// <param name="source">The source.</param>
  /// <returns>The tree, or the diagnostic of the refusal.</returns>
  public static CParseResult Parse(string file, string source) {
    ArgumentNullException.ThrowIfNull(source);
    try {
      return new(CGrammarParser.Parse(source), []);
    } catch (CSyntaxException exception) {
      var descriptor = exception.OutsideSubset ? UnsupportedConstructDescriptor : SyntaxErrorDescriptor;
      return new(null, [descriptor.At(exception.Reason, file, exception.At.Line, exception.At.Column)]);
    }
  }

  /// <summary>Imports a translation unit: parses it, and refuses what parses, as no lowering exists yet.</summary>
  /// <param name="file">The file name, for the diagnostics.</param>
  /// <param name="source">The source.</param>
  /// <returns>The diagnostics of the refusal.</returns>
  public static CImportResult Import(string file, string source) {
    var parsed = Parse(file, source);
    return new(null, parsed.Tree is null ? parsed.Diagnostics
      : [UnsupportedConstructDescriptor.At("the lowering of C to the IR (the frontend parses C17, and imports none of it yet)", file, 1, 1)]);
  }

}
