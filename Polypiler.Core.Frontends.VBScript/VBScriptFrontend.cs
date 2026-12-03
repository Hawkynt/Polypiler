using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Polypiler.Core.Frontends.VBScript.Lowering;
using Polypiler.Core.Frontends.VBScript.Parsing;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.Frontends.VisualBasic.Lowering;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VBScript;

/// <summary>Options controlling how a VBScript 5.8 source file is imported.</summary>
public sealed record VBScriptImportOptions {

  /// <summary>Default import options.</summary>
  public static VBScriptImportOptions Default { get; } = new();

  /// <summary>
  /// Optional contract lines specifying parameter, return, field, or global types, e.g.
  /// <c>Add.a: i32</c>, <c>Add.b: i32</c>, <c>Add.return: i32</c>.
  /// </summary>
  public string? Contracts { get; init; }

}

/// <summary>The result of importing a VBScript 5.8 source file.</summary>
/// <param name="Module">The imported verified IR module, or <see langword="null"/> on failure.</param>
/// <param name="Diagnostics">Diagnostics emitted during lexing, parsing, or lowering.</param>
public sealed record VBScriptImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// Imports VBScript 5.8 source code into Polypiler's structured, statically typed PolyIR using a
/// pure C# lexer, a parser generated from <c>vbscript.pgram</c> (an overlay of the classic Visual Basic
/// grammar), and a type-inferring lowerer.
/// </summary>
public static class VBScriptFrontend {

  /// <summary>VBScript lexical or syntax error.</summary>
  public const string SyntaxErrorCode = "PLY2600";

  /// <summary>Unsupported VBScript language construct.</summary>
  public const string UnsupportedConstructCode = "PLY2601";

  /// <summary>Unsupported or unknown VBScript procedure or function call.</summary>
  public const string UnsupportedCallCode = "PLY2602";

  /// <summary>Unresolved VBScript variable, class, or member symbol.</summary>
  public const string UnresolvedSymbolCode = "PLY2603";

  /// <summary>Malformed or invalid VBScript type contract.</summary>
  public const string InvalidContractCode = "PLY2604";

  /// <summary>Registered diagnostic descriptor for <see cref="SyntaxErrorCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SyntaxError = new(
    SyntaxErrorCode,
    DiagnosticSeverity.Error,
    ExitCode.InvalidSource,
    "VBScript syntax error: {0}",
    "vbscript.frontend.syntax");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedConstructCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedConstruct = new(
    UnsupportedConstructCode,
    DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct,
    "VBScript construct '{0}' is not supported",
    "vbscript.frontend.construct");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedCallCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedCall = new(
    UnsupportedCallCode,
    DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct,
    "VBScript call '{0}' is not supported",
    "vbscript.frontend.call");

  /// <summary>Registered diagnostic descriptor for <see cref="UnresolvedSymbolCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnresolvedSymbol = new(
    UnresolvedSymbolCode,
    DiagnosticSeverity.Error,
    ExitCode.InvalidSource,
    "unresolved VBScript symbol '{0}'",
    "vbscript.frontend.symbol");

  /// <summary>Registered diagnostic descriptor for <see cref="InvalidContractCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InvalidContract = new(
    InvalidContractCode,
    DiagnosticSeverity.Error,
    ExitCode.InvalidSource,
    "invalid VBScript contract: {0}",
    "vbscript.frontend.contract");

  /// <summary>Parses and lowers a VBScript 5.8 source string into a verified PolyIR module.</summary>
  /// <param name="fileName">The logical file path used in diagnostics and module naming.</param>
  /// <param name="source">The VBScript 5.8 source code.</param>
  /// <param name="options">Optional import options such as explicit type contracts.</param>
  /// <returns>The imported verified module, or diagnostics describing any errors.</returns>
  public static VBScriptImportResult Import(string fileName, string source, VBScriptImportOptions? options = null) {
    ArgumentNullException.ThrowIfNull(fileName);
    ArgumentNullException.ThrowIfNull(source);

    var diagnostics = new List<Diagnostic>();
    var tokens = VBScriptLexer.Tokenize(fileName, source, diagnostics);
    if (diagnostics.Count > 0)
      return new(null, diagnostics);

    var program = Parse(fileName, tokens, diagnostics);
    if (diagnostics.Count > 0)
      return new(null, diagnostics);

    // What cscript stops at when it runs, the ReDim of a fixed array, raises its runtime error there (#1725).
    program = VBScriptFixedArrays.Rewritten(program);

    var effective = options ?? VBScriptImportOptions.Default;
    var module = Classic(fileName, program, effective) ?? VBScriptLowerer.Lower(fileName, program, effective, diagnostics);
    if (diagnostics.Count > 0 || module is null)
      return new(null, diagnostics);

    var verifyErrors = IrVerifier.Verify(module);
    if (verifyErrors.Count > 0)
      return new(null, verifyErrors);

    return new(module, []);
  }

  /// <summary>
  /// A program of procedures, constants and variables lowered as the classic Visual Basic module it is
  /// (#1592, ADR 0300): every value a <c>Variant</c> with VBA's operations, typed by the shared
  /// framework as the classic frontend types its own; a contract types a parameter or a result as an
  /// <c>As</c> clause would. <see langword="null"/> for a program the classic lowering does not take -
  /// a class, an object, code outside a procedure, a construct it refuses - which VBScript's own
  /// lowering takes or refuses.
  /// </summary>
  private static IrModule? Classic(string fileName, VbsProgram program, VBScriptImportOptions options) {
    var refused = new List<Diagnostic>();
    var contracts = VBScriptContracts.Parse(fileName, options.Contracts, _ => null, refused);
    foreach (var procedure in program.TopLevelStatements.OfType<VbsProcedureDecl>())
      contracts.AddDocComments(fileName, procedure.Name, procedure.DocComments, procedure.Line, _ => null, refused);
    if (refused.Count > 0 || VBScriptClassic.Module(program, contracts) is not { } classic)
      return null;

    var module = new VbaLowerer(fileName, refused, VisualBasicLocale.Default, new VbaReporting(UnsupportedConstruct, UnresolvedSymbol)).Lower(classic);
    return refused.Count == 0 && module is not null && IrVerifier.Verify(module).Count == 0 ? module with { Name = VBScriptLowerer.DeriveModuleName(fileName) } : null;
  }

  /// <summary>The stack of the thread a parse runs on: the generated parser passes several rules for each level of nesting it follows.</summary>
  private const int ParseStackSize = 64 * 1024 * 1024;

  private static VbsProgram Parse(string fileName, IReadOnlyList<VBScriptToken> tokens, List<Diagnostic> diagnostics) {
    // The parser reports every error as a diagnostic and throws none.
    VbsProgram? program = null;
    var thread = new Thread(() => program = VBScriptParser.Parse(fileName, tokens, diagnostics), ParseStackSize);
    thread.Start();
    thread.Join();
    return program!;
  }

}
