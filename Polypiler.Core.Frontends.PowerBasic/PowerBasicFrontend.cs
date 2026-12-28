using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Polypiler.Core.Frontends.PowerBasic.Lowering;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic;

/// <summary>Options controlling how a PowerBASIC 3.5 source file is imported.</summary>
public sealed record PowerBasicImportOptions {

  /// <summary>Default import options: no <c>$INCLUDE</c> file is found.</summary>
  public static PowerBasicImportOptions Default { get; } = new();

  /// <summary>
  /// The text of a file a <c>$INCLUDE</c> names, as the program writes the name, or <see langword="null"/>
  /// for one that does not exist. Without it every <c>$INCLUDE</c> is reported.
  /// </summary>
  public Func<string, string?>? Include { get; init; }

  /// <summary>
  /// The dialect the source is read in: <c>pb35</c>, PowerBASIC 3.5 for DOS (the default), or <c>pb36</c>,
  /// its last release, whose language is the same.
  /// </summary>
  public string Dialect { get; init; } = PowerBasicFrontend.Dialects[0];

}

/// <summary>The result of importing a PowerBASIC 3.5 source file.</summary>
/// <param name="Module">The imported verified IR module, or <see langword="null"/> on failure.</param>
/// <param name="Diagnostics">Diagnostics emitted during lexing, parsing, or lowering.</param>
public sealed record PowerBasicImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// Imports a PowerBASIC 3.5 for DOS program into Polypiler's structured, statically typed IR: a lexer
/// in C# that also preprocesses (<c>$INCLUDE</c>, <c>$IF</c>, equates), a parser generated from
/// <c>powerbasic.pgram</c>, and a lowering that types every name by its declaration, its suffix or its
/// <c>DEFtype</c>. The main program becomes the public <c>Main</c>, each <c>SUB</c>, <c>FUNCTION</c> and
/// <c>DEF FN</c> a function, each <c>TYPE</c> a struct.
/// </summary>
public static class PowerBasicFrontend {

  /// <summary>The dialects a source is read in, the default first.</summary>
  public static IReadOnlyList<string> Dialects { get; } = ["pb35", "pb36"];

  /// <summary>PowerBASIC lexical or syntax error.</summary>
  public const string SyntaxErrorCode = "PLY1200";

  /// <summary>PowerBASIC construct the frontend does not import.</summary>
  public const string UnsupportedConstructCode = "PLY1201";

  /// <summary>Unresolved PowerBASIC name, type or label, or a type mismatch.</summary>
  public const string UnresolvedSymbolCode = "PLY1202";

  /// <summary>A <c>$INCLUDE</c> file that cannot be found.</summary>
  public const string IncludeNotFoundCode = "PLY1203";

  /// <summary>Registered diagnostic descriptor for <see cref="SyntaxErrorCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SyntaxError = new(
    SyntaxErrorCode,
    DiagnosticSeverity.Error,
    ExitCode.InvalidSource,
    "PowerBASIC syntax error: {0}",
    "powerbasic.frontend.syntax");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedConstructCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedConstruct = new(
    UnsupportedConstructCode,
    DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct,
    "PowerBASIC construct '{0}' is not supported",
    "powerbasic.frontend.construct");

  /// <summary>Registered diagnostic descriptor for <see cref="UnresolvedSymbolCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnresolvedSymbol = new(
    UnresolvedSymbolCode,
    DiagnosticSeverity.Error,
    ExitCode.InvalidSource,
    "unresolved PowerBASIC symbol: {0}",
    "powerbasic.frontend.symbol");

  /// <summary>Registered diagnostic descriptor for <see cref="IncludeNotFoundCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor IncludeNotFound = new(
    IncludeNotFoundCode,
    DiagnosticSeverity.Error,
    ExitCode.InvalidSource,
    "the $INCLUDE file '{0}' is not found",
    "powerbasic.frontend.include");

  /// <summary>The stack the parse and the lowering run on: a program nests its blocks deeper than the default stack of a thread allows.</summary>
  private const int StackSize = 256 * 1024 * 1024;

  /// <summary>Parses and lowers a PowerBASIC 3.5 source string into a verified IR module.</summary>
  /// <param name="fileName">The logical file path used in diagnostics and module naming.</param>
  /// <param name="source">The PowerBASIC source code.</param>
  /// <param name="options">Optional import options such as the resolver of <c>$INCLUDE</c> files.</param>
  /// <returns>The imported verified module, or diagnostics describing any errors.</returns>
  public static PowerBasicImportResult Import(string fileName, string source, PowerBasicImportOptions? options = null) {
    ArgumentNullException.ThrowIfNull(fileName);
    ArgumentNullException.ThrowIfNull(source);
    options ??= PowerBasicImportOptions.Default;
    if (!Dialects.Contains(options.Dialect))
      throw new ArgumentException($"unknown PowerBASIC dialect '{options.Dialect}'; expected {string.Join(", ", Dialects)}", nameof(options));

    PowerBasicImportResult? result = null;
    Exception? failure = null;
    var thread = new Thread(() => {
      try {
        result = Run(fileName, source, options);
      } catch (Exception exception) {
        failure = exception;
      }
    }, StackSize);
    thread.Start();
    thread.Join();
    if (failure is not null)
      System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    return result!;
  }

  private static PowerBasicImportResult Run(string fileName, string source, PowerBasicImportOptions options) {
    var diagnostics = new List<Diagnostic>();
    PbProgram program;
    try {
      program = PbParser.Parse(PbLexer.Tokenize(fileName, source, options.Include ?? (_ => null)), options.Dialect == "pb36");
    } catch (PbIncludeException missing) {
      diagnostics.Add(Diagnostic.Create(IncludeNotFound, At(missing.File, missing.Line), missing.Message));
      return new(null, diagnostics);
    } catch (PbSyntaxException error) {
      diagnostics.Add(Diagnostic.Create(SyntaxError, At(error.File, error.Line), error.Message));
      return new(null, diagnostics);
    }

    var module = new PbLowerer(fileName, diagnostics, new PbReporting(UnsupportedConstruct, UnresolvedSymbol)) { Pb36 = options.Dialect == "pb36" }.Lower(program, ModuleName(fileName));
    if (diagnostics.Count > 0 || module is null)
      return new(null, diagnostics);

    var verifyErrors = IrVerifier.Verify(module);
    return verifyErrors.Count > 0 ? new(null, verifyErrors) : new(module, []);
  }

  private static SourceRange At(string file, int line) => new(file, line, 1, line, 1);

  /// <summary>The module's name: the file's name without its extension, as an identifier.</summary>
  private static string ModuleName(string fileName) {
    var stem = Path.GetFileNameWithoutExtension(fileName);
    var name = new string([.. stem.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_')]);
    return name.Length == 0 || char.IsAsciiDigit(name[0]) ? "Program" + name : name;
  }

}
