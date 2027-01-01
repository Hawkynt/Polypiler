using System;
using System.Collections.Generic;
using System.IO;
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
    if (diagnostics.Count == 0)
      Redefined(fileName, program, diagnostics);
    if (diagnostics.Count > 0)
      return new(null, diagnostics);

    // What cscript stops at when it runs, the ReDim of a fixed array, raises its runtime error there (#1725).
    program = VBScriptFixedArrays.Rewritten(program);

    var module = Classic(fileName, program, options ?? VBScriptImportOptions.Default, diagnostics);
    if (diagnostics.Count > 0 || module is null)
      return new(null, diagnostics);

    var verifyErrors = IrVerifier.Verify(module);
    if (verifyErrors.Count > 0)
      return new(null, verifyErrors);

    return new(module, []);
  }

  /// <summary>
  /// A name the script declares twice at its top level, by <c>Dim</c>, <c>Const</c>, a procedure or a
  /// class, in any letter case: cscript's compile error "Name redefined" (#1882), at the class where one
  /// of the two is a class, at the second declaration otherwise.
  /// </summary>
  private static void Redefined(string fileName, VbsProgram program, List<Diagnostic> diagnostics) {
    var first = new Dictionary<string, (int Line, int Column, bool IsClass)>(StringComparer.OrdinalIgnoreCase);
    foreach (var statement in program.TopLevelStatements) {
      IEnumerable<(string Name, int Line, int Column)> names = statement switch {
        VbsDimDecl dim => dim.Variables.Select(variable => (variable.Name, variable.Line, variable.Column)),
        VbsConstDecl constants => constants.Constants.Select(constant => (constant.Name, constant.Line, constant.Column)),
        VbsProcedureDecl procedure => [(procedure.Name, procedure.Line, procedure.Column)],
        VbsClassDecl type => [(type.Name, type.Line, type.Column)],
        _ => []
      };
      foreach (var (name, line, column) in names) {
        var isClass = statement is VbsClassDecl;
        if (!first.TryGetValue(name, out var earlier)) {
          first[name] = (line, column, isClass);
          continue;
        }

        var (at, atColumn) = earlier.IsClass && !isClass ? (earlier.Line, earlier.Column) : (line, column);
        diagnostics.Add(Diagnostic.Create(SyntaxError, new(fileName, at, atColumn, at, atColumn), $"Name redefined: '{name}'"));
      }
    }
  }

  /// <summary>
  /// The program lowered as the classic Visual Basic module it is (#1592, ADR 0300): every value a
  /// <c>Variant</c> with VBA's operations, typed by the shared framework as the classic frontend types
  /// its own, every class of the program a class of the IR; a contract types a parameter, a result or a
  /// variable as an <c>As</c> clause would. A construct the lowering does not take is a diagnostic.
  /// </summary>
  private static IrModule? Classic(string fileName, VbsProgram program, VBScriptImportOptions options, List<Diagnostic> diagnostics) {
    var classes = new Dictionary<string, IrClassType>(StringComparer.OrdinalIgnoreCase);
    foreach (var type in program.TopLevelStatements.OfType<VbsClassDecl>())
      classes.TryAdd(type.Name, new IrClassType(type.Name));
    IrType? Resolve(string name) => classes.TryGetValue(name, out var type) ? IrType.Object(type) : null;
    var contracts = VBScriptContracts.Parse(fileName, options.Contracts, Resolve, diagnostics);
    foreach (var procedure in program.TopLevelStatements.OfType<VbsProcedureDecl>())
      contracts.AddDocComments(fileName, procedure.Name, procedure.DocComments, procedure.Line, Resolve, diagnostics);
    foreach (var type in program.TopLevelStatements.OfType<VbsClassDecl>())
      foreach (var member in type.Members)
        contracts.AddDocComments(fileName, $"{type.Name}.{member.Name}", member.DocComments, member.Line, Resolve, diagnostics);
    if (diagnostics.Count > 0)
      return null;

    // A script that creates a Scripting.Dictionary carries the class of one (#1846).
    var (withDictionary, dictionary) = VBScriptDictionary.Added(VBScriptClassic.Module(program, contracts), fileName);
    // One that creates a Scripting.FileSystemObject carries the classes of it and of its text stream (#1852), its folders and files (#1942).
    var (withFileSystem, fileSystem) = VBScriptFileSystem.Added(withDictionary, fileName);
    // One that creates a System.Collections.ArrayList carries the class of one (#1890).
    var (withArrayList, arrayList) = VBScriptArrayList.Added(withFileSystem, fileName);
    // One that creates a VBScript.RegExp carries the classes of it, of its matches and of their groups (#1895).
    var (withRegExp, regExp) = VBScriptRegExp.Added(withArrayList, fileName);
    // One that creates an ADODB.Stream carries the class of a text stream (#1924).
    var (classic, adoStream) = VBScriptAdoStream.Added(withRegExp, fileName);
    var lowerer = new VbaLowerer(fileName, diagnostics, VisualBasicLocale.Default, new VbaReporting(UnsupportedConstruct, UnresolvedSymbol)) {
      Script = true,
      Dictionary = dictionary,
      FileSystem = fileSystem?.System,
      TextStream = fileSystem?.Stream,
      FileObjects = fileSystem?.Objects,
      ArrayList = arrayList,
      RegExp = regExp,
      AdoStream = adoStream
    };
    var module = lowerer.Lower(classic);
    return module is null ? null : module with { Name = ModuleName(fileName) };
  }

  /// <summary>The name of the module: the file's name without its extension, of letters, digits and <c>_</c> alone, not starting with a digit; <c>VBScriptModule</c> for a file without a name.</summary>
  private static string ModuleName(string file) {
    var stem = Path.GetFileNameWithoutExtension(file);
    if (string.IsNullOrWhiteSpace(stem))
      return "VBScriptModule";
    var name = new string([.. stem.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_')]);
    return name.Length == 0 || char.IsAsciiDigit(name[0]) ? "_" + name : name;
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
