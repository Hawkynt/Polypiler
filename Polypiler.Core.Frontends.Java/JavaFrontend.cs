using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Java.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Java;

/// <summary>What parsing a Java source produced: the tree, or the diagnostic of why there is none.</summary>
/// <param name="Tree">The compilation unit, or <see langword="null"/> when the source is refused.</param>
/// <param name="Diagnostics">Why the source was refused; empty with a tree.</param>
public sealed record JavaParseResult(JavaNode? Tree, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>What importing a Java source produced: a module, or the reasons there is none.</summary>
/// <param name="Module">The imported module, or <see langword="null"/> when there are diagnostics.</param>
/// <param name="Diagnostics">Why the source was refused.</param>
public sealed record JavaImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// The Java frontend, its syntax layer so far: the source is parsed by the frontend's own lexer and
/// the parser generated from the grammar of the Java Language Specification
/// (<see cref="JavaGrammarParser"/>), for Java SE 17 or 21, without any JDK installed. What javac's
/// parser refuses is refused with <see cref="SyntaxError"/> at javac's place; valid Java the grammar
/// does not read, a module declaration, with <see cref="UnsupportedConstruct"/>. Lowering to the IR
/// comes with the frontend's lowering issues: until then an import refuses every source that parses
/// with <see cref="UnsupportedConstruct"/>, naming the lowering.
/// </summary>
public static class JavaFrontend {

  /// <summary>The code for a source that javac's parser refuses.</summary>
  public const string SyntaxError = "PLY2000";

  /// <summary>The code for valid Java outside the subset the frontend reads.</summary>
  public const string UnsupportedConstruct = "PLY2001";

  /// <summary>The release a source is read as unless another is named: the newest the grammar reads.</summary>
  public const int DefaultRelease = 21;

  /// <summary>The descriptor of <see cref="SyntaxError"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SyntaxErrorDescriptor = new(SyntaxError, DiagnosticSeverity.Error, ExitCode.InvalidSource, "Java syntax error: {0}", "java.syntax");

  /// <summary>The descriptor of <see cref="UnsupportedConstruct"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedConstructDescriptor = new(UnsupportedConstruct, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "Java construct not supported: {0}", "java.subset");

  /// <summary>The releases a source may be read as.</summary>
  public static IReadOnlyList<int> Releases => JavaGrammarParser.Releases;

  /// <summary>Parses a compilation unit.</summary>
  /// <param name="file">The file name, for the diagnostics.</param>
  /// <param name="source">The source.</param>
  /// <param name="release">The release it is read as, one of <see cref="Releases"/>.</param>
  /// <returns>The tree, or the diagnostic of the refusal.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="release"/> is not one of <see cref="Releases"/>.</exception>
  public static JavaParseResult Parse(string file, string source, int release = DefaultRelease) {
    ArgumentNullException.ThrowIfNull(source);
    if (!JavaGrammarParser.Releases.Contains(release))
      throw new ArgumentOutOfRangeException(nameof(release), release, "the release is not one the grammar reads");

    try {
      return new(JavaGrammarParser.Parse(source, release), []);
    } catch (JavaSyntaxException exception) {
      var descriptor = exception.OutsideSubset ? UnsupportedConstructDescriptor : SyntaxErrorDescriptor;
      return new(null, [descriptor.At(exception.Reason, file, exception.At.Line, exception.At.Column)]);
    }
  }

  /// <summary>Imports a compilation unit: parses it, and refuses what parses, as no lowering exists yet.</summary>
  /// <param name="file">The file name, for the diagnostics.</param>
  /// <param name="source">The source.</param>
  /// <param name="release">The release it is read as.</param>
  /// <returns>The diagnostics of the refusal.</returns>
  public static JavaImportResult Import(string file, string source, int release = DefaultRelease) {
    var parsed = Parse(file, source, release);
    return new(null, parsed.Tree is null ? parsed.Diagnostics
      : [UnsupportedConstructDescriptor.At("the lowering of Java to the IR (the frontend parses Java, and imports none of it yet)", file, 1, 1)]);
  }

}
