using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Frontends.Perl.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>The context perl gives an expression: void, scalar, list, or the caller's (unknown until run time).</summary>
internal enum PerlWant {
  Void, Scalar, List, Unknown
}

/// <summary>Lowers the syntax tree of a Perl file into a verified <see cref="IrModule"/>.</summary>
internal sealed partial class PerlLowerer {

  private static readonly HashSet<string> _allowedPragmas = new(StringComparer.Ordinal) {
    "strict", "warnings", "integer", "feature", "constant", "Exporter", "List::Util", "POSIX", "Carp", "Test::More",
    "Scalar::Util", "Hash::Util::FieldHash", "Moose", "Moose::Role", "base", "parent", "vars"
  };

  private static readonly HashSet<string> _objectModules = new(StringComparer.Ordinal) {
    "overload", "Moo", "Mouse", "Object::Pad"
  };

  private static readonly HashSet<string> _magicGlobals = new(StringComparer.Ordinal) {
    "ENV", "ARGV", "0", "!", ",", "/", ";", "SIG", "INC", "STDOUT", "STDERR", "STDIN"
  };

  private static readonly HashSet<string> _testAssertions = new(StringComparer.Ordinal) {
    "is", "ok", "cmp_ok", "is_deeply", "done_testing"
  };

  private sealed class PerlPackageInfo(string name) {
    public string Name { get; } = name;
    public SortedDictionary<string, PerlSub> Functions { get; } = new(StringComparer.Ordinal);
    public List<string> Isa { get; } = [];
  }

  private readonly PerlDocument _document;
  private readonly IReadOnlyDictionary<string, PerlExpr?> _constants;
  private readonly PerlContracts _contracts;
  private readonly PerlImportOptions _options;
  private readonly Dictionary<string, PerlPackageInfo> _packages;
  private readonly Dictionary<string, (string Package, string Name, PerlSub Sub, bool IsPublic)> _subs = new(StringComparer.Ordinal);
  private readonly Dictionary<string, IrFunction> _loweredFunctions = new(StringComparer.Ordinal);
  private readonly Dictionary<string, (IrType ReturnType, List<IrType> ParamTypes)> _signatures = new(StringComparer.Ordinal);

  /// <summary>The position of the array each sub unpacks its <c>@_</c> into, which takes every argument from there on (#2001).</summary>
  private readonly Dictionary<(string Package, string Name), int> _slurping = [];
  private readonly List<IrTypeDeclaration> _types = [];
  private readonly Dictionary<string, IrClassType> _recordTypes = new(StringComparer.Ordinal);
  private readonly List<IrGlobal> _globals = [];
  private readonly List<string> _exports = [];
  private readonly List<string> _testFunctions = [];

  // Per-subroutine state
  private PerlSub? _currentSub;
  private string _currentPackage = "main";
  private string _currentSubName = "";
  private IrType _currentReturnType = IrType.Variant;
  private readonly Dictionary<PerlLexical, IrLocal> _variables = new(ReferenceEqualityComparer.Instance);
  private readonly List<IrLocal> _locals = [];
  private readonly List<IrLocal> _argParams = [];

  /// <summary>The <c>@_</c> of the sub being lowered when it reads <c>@_</c> as a list (#1765), else <see langword="null"/>.</summary>
  private IrLocal? _argsList;

  /// <summary>The statements that unpack the parameters of a sub that takes its <c>@_</c> as a list.</summary>
  private readonly List<IrStmt> _prologue = [];

  /// <summary>The subs, by their key, that take every argument in their <c>@_</c> list.</summary>
  private readonly HashSet<string> _listSubs = new(StringComparer.Ordinal);
  private readonly Dictionary<PerlLexical, IrLambda> _closureLocals = new(ReferenceEqualityComparer.Instance);
  private Dictionary<string, IrLocal>? _captured;
  private readonly Stack<LoopContext> _loops = new();
  private readonly PerlBounds _bounds = new();
  private IrLocal? _topicVar;
  private IrLocal? _evalErrorVar;
  private int _line = 1;
  private bool _integer;
  private int _tempCounter;

  private PerlLowerer(PerlDocument document, IReadOnlyDictionary<string, PerlExpr?> constants, Dictionary<string, PerlPackageInfo> packages, PerlContracts contracts, PerlImportOptions options) {
    this._document = document;
    this._constants = constants;
    this._packages = packages;
    this._contracts = contracts;
    this._options = options;
    this._types.AddRange(contracts.Declarations);
  }

  public static PerlImportResult LowerTree(string file, PerlDocument document, IReadOnlyDictionary<string, PerlExpr?> constants, PerlImportOptions options) {
    try {
      // The arrays given elements of another kind than those they were declared with, which hold scalars of any kind (#1977).
      var widened = new HashSet<PerlLexical>();
      (PerlLowerer Lowerer, IrModule Module, PerlContracts Contracts) Lowered(PerlArgumentTypes? callers) {
        var packages = CollectPackageInfo(document);
        var shells = PreScanClassShells(document, packages);
        IrType? ResolveNamed(string name) {
          if (shells.TryGetValue(name, out var decl))
            return decl is IrClassType c ? IrType.Object(c) : IrType.Object((IrInterfaceType)decl);
          return null;
        }
        var parsed = PerlContracts.Parse(options.Contracts, msg => new Refusal(PerlFrontend.CompileFailed, "compilation failed: " + msg, 1), ResolveNamed);
        while (true) {
          var made = new PerlLowerer(document, constants, packages, parsed, options) { _callers = callers, _widened = widened };
          try {
            return (made, made.BuildModule(file, shells), parsed);
          } catch (WidenArray widen) {
            widened.Add(widen.Array);
          }
        }
      }

      // Parameters that callers pass arrays to take the callers' element types: the first lowering
      // sees what they pass, the second gives each such sub those types (#1595).
      var (lowerer, module, contracts) = Lowered(null);
      if (lowerer._passed.Count > 0 || lowerer._deferredCalls)
        (lowerer, module, contracts) = Lowered(PerlArgumentTypes.Of(lowerer._passed, lowerer._subs, lowerer._recordTypes));
      var problems = IrVerifier.Verify(module);
      return problems.Count == 0
        ? new(module, [], contracts.Recorded, lowerer._exports, lowerer._testFunctions)
        : new(null, problems, [], [], []);
    } catch (Refusal error) {
      var diag = error.Extra is not null
        ? Diagnostic.Create(error.Descriptor, new(file, error.Line, 1, error.Line, 1), error.Detail, error.Extra)
        : Diagnostic.Create(error.Descriptor, new(file, error.Line, 1, error.Line, 1), error.Detail);
      if (error.Cause is not null)
        diag = diag with { Cause = error.Cause };
      return new(null, [diag], [], [], []);
    }
  }

  /// <summary>
  /// The packages of the file as perl's symbol table holds them after compiling it: those that define
  /// subs, and those whose inheritance <c>use parent</c>/<c>use base</c> sets, with their subs by name.
  /// </summary>
  private static Dictionary<string, PerlPackageInfo> CollectPackageInfo(PerlDocument document) {
    var packages = new Dictionary<string, PerlPackageInfo>(StringComparer.Ordinal);
    PerlPackageInfo Get(string name) {
      if (!packages.TryGetValue(name, out var info))
        packages[name] = info = new PerlPackageInfo(name);
      return info;
    }
    foreach (var declaration in document.Subs) {
      var split = declaration.Name.LastIndexOf("::", StringComparison.Ordinal);
      Get(declaration.Name[..split]).Functions[declaration.Name[(split + 2)..]] = declaration.Sub;
    }
    foreach (var statement in PerlWalk.Descendants(document).OfType<PerlUse>()) {
      if (statement is not { No: false, Module: "base" or "parent", EmptyImports: false })
        continue;
      var parents = ConstantStrings(statement.Imports).Where(s => s != "-norequire").ToList();
      if (parents.Count > 0)
        Get(statement.Package).Isa.AddRange(parents);
    }
    return packages;
  }

  private static IEnumerable<string> ConstantStrings(PerlExpr? expression) => expression switch {
    PerlString s => [s.Value],
    PerlWords w => w.Words,
    PerlList l => l.Items.SelectMany(ConstantStrings),
    _ => []
  };

  private IrModule BuildModule(string file, Dictionary<string, IrTypeDeclaration> shells) {
    this.ValidateBeginBlocks();
    var packages = this._packages.Count > 0
      ? this._packages
      : new Dictionary<string, PerlPackageInfo> { ["main"] = new PerlPackageInfo("main") };
    var functions = new List<IrFunction>();
    this.InitializeClassesAndInterfaces(shells, packages, functions);
    this.CollectPackages(packages);
    var testFile = this.ValidateTopLevel();
    var program = testFile ? null : this.ProgramBody();

    if (this._subs.Count == 0 && !testFile && functions.Count == 0 && program is null)
      throw new Refusal(PerlFrontend.SubUnsupported, "a file without subroutines", 1);

    this.CollectPackageVariables();
    foreach (var (key, entry) in this._subs.Where(sub => !this._replaced.Contains(sub.Key))) {
      this._signatures[key] = (this.ReturnTypeOf(entry.Package, entry.Name), this.PredictParameterTypes(entry.Package, entry.Name, entry.Sub));
      if (this._argsList is not null)
        this._listSubs.Add(key);
    }
    foreach (var (key, entry) in this._subs.Where(sub => !this._replaced.Contains(sub.Key)).OrderBy(e => e.Key, StringComparer.Ordinal))
      if (this.InferResult(entry.Package, entry.Name, entry.Sub) is { } result) {
        this._inferredResults[(entry.Package, entry.Name)] = result;
        this._signatures[key] = (result, this._signatures[key].ParamTypes);
      }
    if (program is not null)
      this.CollectModuleState(program);

    foreach (var (_, entry) in this._subs.Where(sub => !this._replaced.Contains(sub.Key)).OrderBy(e => e.Key, StringComparer.Ordinal)) {
      var fn = this.LowerSubroutine(entry.Package, entry.Name, entry.Sub, entry.IsPublic);
      this._loweredFunctions[entry.Name] = fn;
      functions.Add(fn);
    }

    if (testFile)
      this.LowerTestFile(file);
    else if (program is not null)
      functions.Add(this.LowerProgram(program));

    foreach (var extra in this._loweredFunctions.Values) {
      if (!functions.Contains(extra))
        functions.Add(extra);
    }

    var moduleName = this.ChooseModuleName(file);
    var module = new IrModule(moduleName, WithHelpers([.. functions.Select(this.WithModuleState), .. this._generated.Values])) {
      Types = this._types,
      Globals = this._globals
    };
    return IrVariants.Uses(module) ? module with { DynamicSemantics = PerlSemantics.Instance.Language } : module;
  }

  private string ChooseModuleName(string file) {
    var nonMain = this._packages.Keys.Where(p => p != "main").OrderBy(p => p, StringComparer.Ordinal).FirstOrDefault();
    if (nonMain is not null)
      return nonMain.Replace("::", ".", StringComparison.Ordinal);
    var stem = Path.GetFileNameWithoutExtension(file);
    return string.IsNullOrWhiteSpace(stem) ? "PerlModule" : stem;
  }

  /// <summary>
  /// The compile-time code of the file, in the order perl runs it: every <c>use</c> must name a module
  /// of the subset, and a <c>BEGIN</c> block of the file's own is refused.
  /// </summary>
  private void ValidateBeginBlocks() {
    foreach (var node in PerlWalk.Descendants(this._document)) {
      if (node is PerlPhaseBlock { Phase: "BEGIN" })
        throw new Refusal(PerlFrontend.SubUnsupported, "user BEGIN block", 1);
      // The code of the other phases would run at its own time; it is refused rather than dropped (#1908).
      if (node is PerlPhaseBlock phase && phase.Body.Statements.Any(statement => !IsOpless(statement)))
        throw new Refusal(PerlFrontend.SubUnsupported, $"{phase.Phase} block", phase.Line);
      if (node is PerlUse { Module: { } numberTheory } imported && IsNumberTheoryModule(numberTheory)) {
        this.ImportNumberTheory(imported);
        continue;
      }
      if (node is not PerlUse { Module: { } module } use || use.EmptyImports)
        continue;
      if (module is "bigint" or "bignum" or "bigrat" or "Math::BigInt")
        throw new Refusal(PerlFrontend.ScalarUnsupported, $"use {module}", 1);
      if (_objectModules.Contains(module))
        throw new Refusal(PerlFrontend.ObjectSystemUnsupported, $"use {module}", 1, cause: "OBJ-CLASSES");
      if (module == "utf8")
        continue;
      if (!_allowedPragmas.Contains(module))
        throw new Refusal(PerlFrontend.UnresolvedModule, module, 1);
      if (module is "base" or "parent")
        foreach (var parentPkg in ConstantStrings(use.Imports).Where(s => s != module && s != "-norequire"))
          if (parentPkg != "Exporter" && !this._packages.ContainsKey(parentPkg))
            throw new Refusal(PerlFrontend.ObjectSystemUnsupported, $"use {module} '{parentPkg}'", 1, cause: "OBJ-CLASSES");
    }
  }

  private void CollectPackages(Dictionary<string, PerlPackageInfo> packages) {
    var runtimeExports = this.CollectRuntimeExports();

    foreach (var (pkgName, pkg) in packages) {
      var nonExporterIsa = pkg.Isa.Concat(this._directives.Isa.GetValueOrDefault(pkgName) ?? []).Any(i => i != "Exporter");
      if (!this._classesByPkg.ContainsKey(pkgName) && nonExporterIsa)
        throw new Refusal(PerlFrontend.ObjectSystemUnsupported, $"@{pkgName}::ISA", 1, cause: "OBJ-VIRTUAL");

      var explicitExports = runtimeExports.GetValueOrDefault(pkgName) ?? [];
      foreach (var (subName, sub) in pkg.Functions) {
        if (this._classSubKeys.Contains($"{pkgName}::{subName}"))
          continue;
        if (subName is "AUTOLOAD" or "DESTROY")
          throw new Refusal(PerlFrontend.SubUnsupported, subName, 1);
        if (sub.Prototype is { Length: > 0 })
          throw new Refusal(PerlFrontend.SubUnsupported, $"prototype ({sub.Prototype}) on sub {subName}", 1);

        // A package's subs are callable by their full names whether it exports them or not: without an
        // export list, every sub not marked private by a leading underscore is its interface, as in main.
        var listed = pkgName != "main" && runtimeExports.ContainsKey(pkgName) ? explicitExports.Contains(subName) : !subName.StartsWith('_');
        var isPublic = pkgName == "main"
          ? (this._options.ExportFilter is null ? listed : this._options.ExportFilter.Contains(subName))
          : (listed && (this._options.ExportFilter is null || this._options.ExportFilter.Contains(subName)));
        var key = pkgName == "main" ? subName : $"{pkgName}::{subName}";
        this._subs[key] = (pkgName, subName, sub, isPublic);
        this.RegisterCopies(key, pkgName, subName, sub);
        if (isPublic)
          this._exports.Add(pkgName == "main" ? $"main::{subName}" : key);
      }
    }
  }

  /// <summary>The statements of the program outside any sub, with those of <c>package NAME BLOCK</c> in place.</summary>
  private IEnumerable<PerlStatement> TopLevel() {
    IEnumerable<PerlStatement> Flatten(IEnumerable<PerlStatement> statements) {
      foreach (var statement in statements) {
        if (statement is PerlPackage { Body: { } body }) {
          foreach (var inner in Flatten(body.Statements))
            yield return inner;
          continue;
        }
        yield return statement;
      }
    }
    return Flatten(this._document.Statements);
  }

  /// <summary>Every node of the program's own code: the top-level statements, without the subs and the compile-time code.</summary>
  private IEnumerable<PerlNode> ProgramNodes()
    => this.TopLevel().Where(s => s is not (PerlSubDeclaration or PerlUse or PerlPhaseBlock)).SelectMany(s => PerlWalk.Descendants(s, intoSubs: false));

  /// <summary>
  /// Refuses the top-level code outside the subset; whether the file is a Test::More test, whose statements
  /// are lowered once the subs' signatures are known.
  /// </summary>
  private bool ValidateTopLevel() {
    var nodes = this.ProgramNodes().ToList();
    if (nodes.Any(n => n is PerlCall { Builtin: false } call && _testAssertions.Contains(call.Name)))
      return true;

    foreach (var node in nodes) {
      if (node is PerlCall { Builtin: true, Name: "system" or "exec" or "open" } call)
        throw new Refusal(PerlFrontend.SubUnsupported, $"top-level {call.Name}", 1);
      if (node is PerlCall { Builtin: true, Name: "tie" })
        throw new Refusal(PerlFrontend.MagicUnsupported, "tie", 1);
    }
    return false;
  }

  private void LowerTestFile(string file) {
    var testName = "test_" + Path.GetFileNameWithoutExtension(file);
    this.ResetSubState("main", testName, null, IrType.Void);

    var stmts = new List<IrStmt>();
    // Every statement runs in its order (#1908): the calls of Test::More as assertions, the others as statements.
    foreach (var statement in this.TopLevel()) {
      this._line = statement.Line;
      this._integer = statement.Integer;
      if (IsOpless(statement) || this.IsDirective(statement))
        continue;
      if (statement is PerlExpressionStatement { Modifier: null, Expression: PerlCall { Builtin: false } call } && _testMoreCalls.Contains(call.Name))
        this.LowerTestMoreCall(call, stmts);
      else
        this.LowerStatement(statement, stmts, PerlWant.Void, false);
    }
    stmts.Add(new IrReturn(null));
    var fn = new IrFunction(testName, true, IrType.Void, [], [.. this._locals], new(stmts));
    this._loweredFunctions[testName] = fn;
    this._testFunctions.Add(testName);
  }

  private void LowerTestMoreCall(PerlCall call, List<IrStmt> stmts) {
    var name = call.Name;
    var argOps = call.Arguments ?? [];
    if (name is "done_testing" or "plan")
      return;
    if (name is "diag" or "note") {
      this.LowerTestMoreMessage(name == "diag", argOps, stmts);
      return;
    }
    if (name == "cmp_ok" && argOps.Count >= 3 && argOps[1] is not PerlString { Value: "==" })
      throw this.Fail(PerlFrontend.SubUnsupported, "cmp_ok with an operator other than ==");
    if (name == "ok" && argOps.Count >= 1) {
      var cond = this.Truth(this.LiftExpr(argOps[0], PerlWant.Scalar));
      stmts.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, cond),
        new([new IrThrow(new IrNew(IrType.Object(IrExceptionClass.AssertionException),
          IrExceptionClass.Constructor(IrExceptionClass.AssertionException, 1), [new IrStrConst("ok assertion failed")]))]), null));
      return;
    }
    if (name == "is" && argOps.Count >= 2) {
      var actual = this.LiftExpr(argOps[0], PerlWant.Scalar);
      var expected = this.LiftExpr(argOps[1], PerlWant.Scalar);
      // Test::More's is compares with eq.
      var eq = actual.Type == IrType.String && expected.Type == IrType.String
        ? (IrExpr)new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [actual, expected])
        : Dynamic(actual, expected)
          ? new IrCall(PerlHelpers.StringCompare, IrType.Bool, [new IrConst(IrType.I32, 0), this.Boxed(actual), this.Boxed(expected)])
          : new IrBinary(IrBinaryOp.Equal, actual, this.ToType(expected, actual.Type));
      stmts.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, eq),
        new([new IrThrow(new IrNew(IrType.Object(IrExceptionClass.AssertionException),
          IrExceptionClass.Constructor(IrExceptionClass.AssertionException, 1), [new IrStrConst("is assertion failed")]))]), null));
      return;
    }
    if (name == "cmp_ok" && argOps.Count >= 3) {
      var actual = this.LiftExpr(argOps[0], PerlWant.Scalar);
      var expected = this.LiftExpr(argOps[2], PerlWant.Scalar);
      var eq = Dynamic(actual, expected) ? this.DynamicComparison(IrBinaryOp.Equal, actual, expected) : new IrBinary(IrBinaryOp.Equal, actual, this.ToType(expected, actual.Type));
      stmts.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, eq),
        new([new IrThrow(new IrNew(IrType.Object(IrExceptionClass.AssertionException),
          IrExceptionClass.Constructor(IrExceptionClass.AssertionException, 1), [new IrStrConst("cmp_ok assertion failed")]))]), null));
      return;
    }
    // is_deeply, and an assertion without the arguments it compares, would check nothing.
    throw this.Fail(PerlFrontend.SubUnsupported, $"the Test::More call {name} with {argOps.Count} argument(s)");
  }

  private void ResetSubState(string package, string name, PerlSub? sub, IrType retType) {
    this._currentSub = sub;
    this._currentPackage = package;
    this._currentSubName = name;
    this._currentReturnType = retType;
    this._variables.Clear();
    this._locals.Clear();
    this._argParams.Clear();
    this._argsList = null;
    this._prologue.Clear();
    this._closureLocals.Clear();
    this._captured = null;
    this._loops.Clear();
    this._topicVar = null;
    this._evalErrorVar = null;
    this._line = sub?.Line ?? 1;
    this._integer = false;
    this._tempCounter = 0;
    this.SeedModuleState();
  }

  /// <summary>The type a sub returns: its contract's, or a scalar of any kind.</summary>
  private IrType ReturnTypeOf(string package, string name)
    => this._contracts.TryGetType(package, this.Original(package, name), "return", out var type) ? type
      : this._inferredResults.TryGetValue((package, this.Original(package, name)), out var inferred) ? inferred : IrType.Variant;

  /// <summary>The types of a sub's parameters, as <see cref="ExtractParameters"/> will find them, for the calls lowered before the sub.</summary>
  private List<IrType> PredictParameterTypes(string package, string name, PerlSub sub) {
    this.ResetSubState(package, name, sub, IrType.Void);
    var parameters = new List<IrLocal>();
    this.ExtractParameters(sub, sub.Body!.Statements, package, name, parameters, new HashSet<PerlStatement>(ReferenceEqualityComparer.Instance), listForm: true);
    return [.. parameters.Select(parameter => parameter.Type)];
  }

  private IrFunction LowerSubroutine(string package, string name, PerlSub sub, bool isPublic) {
    var retType = this.ReturnTypeOf(package, name);
    this.ResetSubState(package, name, sub, retType);
    this._line = 1;

    var nodes = sub.Body!.Statements;
    var parameters = new List<IrLocal>();
    var consumed = new HashSet<PerlStatement>(ReferenceEqualityComparer.Instance);
    var statements = new List<IrStmt>();

    this.ExtractParameters(sub, nodes, package, name, parameters, consumed, listForm: true);
    statements.AddRange(this._prologue);
    this.LowerStatements(nodes, statements, consumed, PerlWant.Unknown, allowImplicitReturn: true);

    if (statements.Count == 0 || statements[^1] is not IrReturn)
      statements.Add(new IrReturn(this.ReturnedNothing()));

    var irName = this.IrFunctionName(package, name);
    return new(irName, isPublic, this._currentReturnType, parameters, [.. this._locals], new(statements));
  }

  /// <summary>The names <c>our @EXPORT = ...</c> and <c>our @EXPORT_OK = ...</c> at the top level give each package.</summary>
  private Dictionary<string, HashSet<string>> CollectRuntimeExports() {
    var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    foreach (var statement in this.TopLevel()) {
      if (statement is not PerlExpressionStatement { Modifier: null, Expression: PerlAssign { Operator: "=", Target: var target, Value: var value } })
        continue;
      var array = Unparen(target) switch {
        PerlDeclaration { Kind: PerlDeclarator.Our, Variables: [{ Sigil: '@', Name: "EXPORT" or "EXPORT_OK" } v] } => v,
        PerlVariable { Sigil: '@' } v when ShortName(v.Name) is "EXPORT" or "EXPORT_OK" => v,
        _ => null
      };
      if (array is null)
        continue;
      var targetPkg = array.Name.Contains("::", StringComparison.Ordinal) ? array.Name[..array.Name.LastIndexOf("::", StringComparison.Ordinal)] : statement.Package;
      if (!result.TryGetValue(targetPkg, out var set))
        result[targetPkg] = set = new HashSet<string>(StringComparer.Ordinal);
      foreach (var s in ConstantStrings(value))
        set.Add(s);
    }
    return result;
  }

  private static string ShortName(string name) {
    var split = name.LastIndexOf("::", StringComparison.Ordinal);
    return split < 0 ? name : name[(split + 2)..];
  }

  private static PerlExpr Unparen(PerlExpr expression)
    => expression is PerlList { Parenthesized: true, Items: [var only] } && only is PerlDeclaration or PerlVariable ? only : expression;

  private string IrFunctionName(string package, string name) {
    if (package == "main" || this._subs.Values.Count(e => e.Name == name) == 1)
      return name;
    return $"{package.Replace("::", "_", StringComparison.Ordinal)}_{name}";
  }

  // ---- parameters ----

  /// <summary>The statements of a body that perl compiles into code (a <c>use</c>, a <c>package</c> or a nested <c>sub</c> compile to none).</summary>
  private static bool IsOpless(PerlStatement statement)
    => statement is PerlUse or PerlPackage { Body: null } or PerlSubDeclaration or PerlPhaseBlock or PerlEmpty;

  /// <summary><c>my ($a, $b) = @_;</c> as the first statement of a body: the declared variables.</summary>
  private static PerlDeclaration? MatchParamUnpack(IReadOnlyList<PerlStatement> nodes, out PerlStatement statement) {
    statement = null!;
    var first = nodes.FirstOrDefault(s => !IsOpless(s));
    if (first is PerlExpressionStatement { Modifier: null, Expression: PerlAssign { Operator: "=", Target: PerlDeclaration { Kind: PerlDeclarator.My, Parenthesized: true } declaration, Value: PerlVariable { Sigil: '@', Name: "_" } } }
        && declaration.Variables.All(v => v.Lexical is not null)) {
      statement = first;
      return declaration;
    }
    return null;
  }

  private void ExtractParameters(PerlSub sub, IReadOnlyList<PerlStatement> nodes, string package, string name, List<IrLocal> parameters, HashSet<PerlStatement> consumed, bool listForm = false) {
    var nonState = nodes.Where(n => !IsOpless(n)).ToList();
    if (nonState.Count == 0 && sub.Signature is null)
      return;

    // Form 5 (#1765): a named sub that reads @_ beyond its unpacking takes every argument in its @_ list.
    if (listForm && sub.Signature is null && ReadsArgumentList(sub, nodes)) {
      this.TakeArgumentList(nodes, package, name, parameters, consumed);
      return;
    }

    // Form 1: `my ($a, $b) = @_;`
    if (MatchParamUnpack(nodes, out var assign) is { } unpack) {
      consumed.Add(assign);
      foreach (var target in unpack.Variables) {
        if (target.Sigil is '$' or '@') {
          var lex = target.Name;
          if (target.Sigil == '@')
            this._slurping.TryAdd((package, name), parameters.Count);
          var ptype = this.ProvenParameter(sub, package, name, parameters.Count, target.Lexical, this.ResolveParamType(package, name, lex, target.Sigil == '@'));
          var param = new IrLocal(lex, ptype);
          if (!this._variables.TryAdd(target.Lexical!, param))
            throw this.Fail(PerlFrontend.SubUnsupported, $"duplicate parameter {lex}");
          parameters.Add(param);
        }
      }
      return;
    }

    // Form 2: a signature binds the scalars of the pad that have contract types, and its own scalars
    // without one as scalars of any kind, in pad order.
    if (sub.Signature is not null) {
      var signature = new Dictionary<PerlLexical, PerlParameter>(ReferenceEqualityComparer.Instance);
      foreach (var parameter in sub.Signature)
        if (parameter is { Sigil: '$', Variable.Lexical: { } own })
          signature[own] = parameter;
      foreach (var lexical in sub.Unit.Lexicals) {
        if (lexical.Sigil != '$')
          continue;
        IrType? type = this._contracts.TryGetType(package, name, lexical.Name, out var ct) ? ct : null;
        if (type is null && signature.TryGetValue(lexical, out var own)) {
          if (own.Default is not null)
            throw this.Fail(PerlFrontend.SubUnsupported, $"the default of the signature parameter ${lexical.Name} without a contract");
          type = IrType.Variant;
        }
        if (type is not null) {
          var param = new IrLocal(lexical.Name, type);
          if (this._variables.TryAdd(lexical, param))
            parameters.Add(param);
        }
      }
      return;
    }

    // Form 3: leading `my $a = shift;` statements.
    foreach (var stmt in nonState) {
      if (ShiftedParameter(stmt) is { } variable) {
        consumed.Add(stmt);
        var ptype = this.ProvenParameter(sub, package, name, parameters.Count, variable.Lexical, this.ResolveParamType(package, name, variable.Name, false));
        var param = new IrLocal(variable.Name, ptype);
        this._variables[variable.Lexical!] = param;
        parameters.Add(param);
      } else {
        break;
      }
    }
    if (parameters.Count > 0)
      return;

    // Form 4: direct `$_[N]` reads synthesize parameters $arg0, $arg1, ...
    var argIndices = new SortedSet<int>();
    foreach (var node in PerlWalk.Descendants(sub.Body!, intoSubs: false))
      if (node is PerlElement { Hash: false, Aggregate: PerlVariable { Sigil: '@', Name: "_" }, Index: PerlNumber { Value.IsIntegral: true } index } && index.Value.Integer is >= 0 and < 256)
        argIndices.Add((int)index.Value.Integer);
    if (argIndices.Count > 0) {
      var max = argIndices.Max;
      for (var i = 0; i <= max; ++i) {
        var pname = $"arg{i}";
        var ptype = this._contracts.TryGetType(package, name, pname, out var t) ? t : IrType.Variant;
        var param = new IrLocal(pname, ptype);
        parameters.Add(param);
        this._argParams.Add(param);
      }
    }
  }

  /// <summary>The variable a <c>my $a = shift;</c> statement declares, or <see langword="null"/>.</summary>
  private static PerlVariable? ShiftedParameter(PerlStatement statement)
    => statement is PerlExpressionStatement { Modifier: null, Expression: PerlAssign { Operator: "=", Target: PerlDeclaration { Kind: PerlDeclarator.My, Parenthesized: false, Variables: [{ Sigil: '$' } variable] }, Value: PerlCall { Builtin: true, Name: "shift" } } }
      ? variable : null;

  /// <summary>
  /// Whether a sub reads <c>@_</c> beyond what its parameters take (#1765): <c>@_</c> as a list,
  /// <c>scalar(@_)</c>, or <c>$_[N]</c> beside an unpacking or past the parameters it gives.
  /// </summary>
  private static bool ReadsArgumentList(PerlSub sub, IReadOnlyList<PerlStatement> nodes) {
    var allowed = new HashSet<PerlNode>(ReferenceEqualityComparer.Instance);
    var unpacked = MatchParamUnpack(nodes, out var unpack) is not null;
    if (unpacked)
      allowed.Add(((PerlAssign)((PerlExpressionStatement)unpack).Expression).Value);
    var shifts = nodes.Where(n => !IsOpless(n)).TakeWhile(statement => ShiftedParameter(statement) is not null).ToList();
    var shifted = shifts.Count > 0;
    foreach (var shift in shifts)
      allowed.UnionWith(PerlWalk.Descendants(shift));
    var walked = PerlWalk.Descendants(sub.Body!, intoSubs: false).ToList();
    if (!unpacked && !shifted)
      foreach (var node in walked)
        if (node is PerlElement { Hash: false, Aggregate: PerlVariable { Sigil: '@', Name: "_", Lexical: null } aggregate, Index: PerlNumber { Value.IsIntegral: true } index } && index.Value.Integer is >= 0 and < 256)
          allowed.Add(aggregate);
    // A `shift` or a `pop` without an array past the leading `my $a = shift;` takes from the list (#1907).
    return walked.Any(node => node is PerlVariable { Sigil: '@', Name: "_", Lexical: null } && !allowed.Contains(node)
      || node is PerlCall { Builtin: true, Name: "shift" or "pop", Arguments: null or [] } && !allowed.Contains(node));
  }

  /// <summary>
  /// Gives a sub the one parameter <c>@_</c>, a list, as perl passes its arguments (#1765). Its elements
  /// are of the one type every caller passes, and scalars of any kind where the callers' arguments are
  /// mixed (<see cref="ArgumentListType"/>). The scalars an unpacking or the leading <c>shift</c>s declare become locals
  /// read from it, <c>undef</c> where the call passed fewer; each <c>shift</c> takes its argument off
  /// the list, as perl's does.
  /// </summary>
  private void TakeArgumentList(IReadOnlyList<PerlStatement> nodes, string package, string name, List<IrLocal> parameters, HashSet<PerlStatement> consumed) {
    var args = new IrLocal("_args", this.ArgumentListType(package, name));
    parameters.Add(args);
    this._argsList = args;
    if (MatchParamUnpack(nodes, out var unpack) is { } declaration) {
      consumed.Add(unpack);
      for (var index = 0; index < declaration.Variables.Count; ++index) {
        var target = declaration.Variables[index];
        if (target.Sigil != '$')
          throw this.Fail(PerlFrontend.SubUnsupported, $"the array @{target.Name} unpacked from an @_ the sub reads as a list");
        var type = this.ResolveParamType(package, name, target.Name, false);
        var local = this.DeclareLocal(target.Name, type, target.Lexical);
        this._prologue.Add(new IrDeclare(local, this.ToType(this.ArgumentAt(new IrConst(IrType.I32, index)), type)));
      }
      return;
    }

    foreach (var statement in nodes.Where(n => !IsOpless(n))) {
      if (ShiftedParameter(statement) is not { } variable)
        break;
      consumed.Add(statement);
      var type = this.ResolveParamType(package, name, variable.Name, false);
      var local = this.DeclareLocal(variable.Name, type, variable.Lexical);
      var count = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(args)]);
      this._prologue.Add(new IrDeclare(local, this.ToType(this.ArgumentAt(new IrConst(IrType.I32, 0)), type)));
      this._prologue.Add(new IrIf(new IrBinary(IrBinaryOp.Greater, count, new IrConst(IrType.I32, 0)),
        new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [new IrLocalRef(args), new IrConst(IrType.I32, 0)]))]), null));
    }
  }

  /// <summary>
  /// The argument at an index of the <c>@_</c> list, counted from the end when negative; <c>undef</c> past
  /// either end, as perl reads it. A function of the module per list type reads it, so the index is
  /// evaluated once.
  /// </summary>
  private IrExpr ArgumentAt(IrExpr index) {
    var list = this._argsList!.Type;
    var name = "PerlArgumentAt_" + new string([.. list.ToString().Select(c => char.IsLetterOrDigit(c) ? c : '_')]);
    return this.CallGenerated(name, () => {
      var (args, position) = (new IrLocal("args", list), new IrLocal("index", IrType.I32));
      var count = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(args)]);
      var zero = new IrConst(IrType.I32, 0);
      var at = new IrConditional(new IrBinary(IrBinaryOp.Less, new IrLocalRef(position), zero),
        new IrBinary(IrBinaryOp.Add, count, new IrLocalRef(position)), new IrLocalRef(position));
      var inside = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.GreaterOrEqual, at, zero), new IrBinary(IrBinaryOp.Less, at, count));
      var read = this.Boxed(new IrCollection(IrCollectionOp.ListGet, list.Element!, [new IrLocalRef(args), at]));
      return new IrFunction(name, false, IrType.Variant, [args, position], [], new IrBlock([new IrReturn(new IrConditional(inside, read, Undefined()))]));
    }, new IrLocalRef(this._argsList), index);
  }

  private IrType ResolveParamType(string package, string func, string paramName, bool isArray) {
    if (this._contracts.TryGetType(package, this.Original(package, func), paramName, out var type))
      return type;
    // An array a sub unpacks its arguments into holds scalars of any kind, as perl's does (#2001).
    return isArray ? IrType.List(IrType.Variant) : IrType.Variant;
  }

  private IrLocal DeclareLocal(string name, IrType type, PerlLexical? lexical = null) {
    var unique = name;
    var suffix = 2;
    while (this._locals.Any(l => l.Name == unique) || this._variables.Values.Any(l => l.Name == unique) || this._innerNames.Contains(unique))
      unique = $"{name}_{suffix++}";
    var local = new IrLocal(unique, type);
    this._locals.Add(local);
    if (lexical is not null)
      this._variables[lexical] = local;
    return local;
  }

  private IrLocal TempLocal(IrType type, string prefix = "_t")
    => this.DeclareLocal($"{prefix}{++this._tempCounter}", type);

  /// <summary>The local a lexical reads: its own, or inside an anonymous sub the outer local of the same name.</summary>
  private bool TryLocal(PerlLexical lexical, out IrLocal local) {
    if (this._variables.TryGetValue(lexical, out local!))
      return true;
    if (this._captured is not null && lexical.Sigil == '$' && this._captured.TryGetValue(lexical.Name, out local!))
      return true;
    return false;
  }

  // ---- calls ----

  private IrExpr LowerCall(PerlCall call) {
    var calleeName = this.QualifiedCallee(call.Name);
    var argOps = call.Arguments ?? [];

    var shortName = ShortName(calleeName);
    if (shortName is "croak" or "confess") {
      var msg = argOps.Count > 0 ? this.LiftExpr(argOps[0], PerlWant.List) : new IrStrConst("error");
      return new IrThrowExpression(IrType.I64, new IrNew(IrType.Object(IrExceptionClass.Exception),
        IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [msg.Type == IrType.String ? msg : new IrStrConst(shortName)]));
    }
    if (shortName is "floor" or "ceil") {
      var arg = this.ToType(this.LiftExpr(argOps[0], PerlWant.List), IrType.F64);
      return new IrIntrinsic(shortName == "floor" ? IrIntrinsicOp.Floor : IrIntrinsicOp.Ceiling, IrType.F64, [arg]);
    }
    if (shortName is "min" or "max" && argOps.Count >= 2) {
      var acc = this.LiftExpr(argOps[0], PerlWant.List);
      var op = shortName == "min" ? IrIntrinsicOp.Min : IrIntrinsicOp.Max;
      for (var i = 1; i < argOps.Count; ++i) {
        var next = this.LiftExpr(argOps[i], PerlWant.List);
        if (Dynamic(acc, next)) {
          acc = this.DynamicMinMax(shortName == "min", acc, next);
          continue;
        }
        var common = this._bounds.CommonType(acc, next, m => this.Fail(PerlFrontend.ScalarUnsupported, m));
        acc = new IrIntrinsic(op, common, [PerlBounds.Promote(acc, common), PerlBounds.Promote(next, common)]);
      }
      return acc;
    }
    if (shortName is "sum" or "sum0") {
      if (argOps.Count == 0)
        return new IrConst(IrType.I64, 0);
      var acc = this.LiftExpr(argOps[0], PerlWant.List);
      for (var i = 1; i < argOps.Count; ++i) {
        var next = this.LiftExpr(argOps[i], PerlWant.List);
        acc = this.LowerNumericBinary("add", acc, next);
      }
      return acc;
    }

    var lookupKey = this._subs.ContainsKey(calleeName) ? calleeName
      : this._subs.ContainsKey($"{this._currentPackage}::{shortName}") ? $"{this._currentPackage}::{shortName}"
      : null;

    if (lookupKey is null)
      throw this.Fail(PerlFrontend.UnresolvedModule, calleeName);
    this.CheckSeparatorFor(this._subs[lookupKey].Sub, $"a call of {shortName}");

    var args = argOps.Select(a => this.LiftExpr(a, PerlWant.List)).ToList();
    // A sub that reads its @_ as a list takes every argument in it (#1765): of the type its list holds, or
    // in the copy made for the one type this call passes.
    if (this._listSubs.Contains(lookupKey)) {
      if (argOps.Any(argument => argument is PerlVariable { Sigil: '@' or '%' } or PerlDeref { Sigil: '@' or '%' } or PerlList))
        throw this.Fail(PerlFrontend.SubUnsupported, "a list flattened into the @_ of a sub that reads @_ as a list");
      var listKey = this.ListCallTarget(lookupKey, args);
      var listEntry = this._subs[listKey];
      var (listResult, listParameters) = this._signatures[listKey];
      var element = listParameters[0].Element!;
      return new IrCall(this.IrFunctionName(listEntry.Package, listEntry.Name), listResult,
        [new IrCollection(IrCollectionOp.ListOf, listParameters[0], [.. args.Select(argument => this.ToType(argument, element))])]);
    }
    lookupKey = this.CallTarget(lookupKey, args);
    var entry = this._subs[lookupKey];
    var irTarget = this.IrFunctionName(entry.Package, entry.Name);
    var (retType, parameterTypes) = this._signatures[lookupKey];
    if (this._slurping.TryGetValue((entry.Package, entry.Name), out var slurp) && slurp < args.Count)
      args = [.. args.Take(slurp), this.Slurped(args.Skip(slurp).ToList(), parameterTypes[slurp])];
    // A sub called with fewer arguments than it unpacks sees undef in the rest.
    for (var i = args.Count; i < parameterTypes.Count; ++i)
      args.Add(DefaultExpr(parameterTypes[i]));
    // A scalar of any kind passes boxed, and one taken where the sub's contract fixes a kind unboxed.
    // An object passed to a receiver whose class the callers decide is only recorded by the first lowering (#1888).
    var passed = args.Take(parameterTypes.Count).Select((argument, index) => this.DeferredReceiver(lookupKey, index, argument) ? Undefined()
      : argument.Type.IsVariant || parameterTypes[index].IsVariant ? this.ToType(argument, parameterTypes[index]) : argument).ToList();
    var extra = args.Skip(parameterTypes.Count).ToList();
    if (extra.All(IsPure))
      return new IrCall(irTarget, retType, passed);
    return this.CallDroppingExtras(irTarget, retType, passed, extra);
  }

  /// <summary>
  /// The arguments a call passes from the array a sub unpacks its <c>@_</c> into on (#2001): perl
  /// flattens them, an array by its elements and a hash by its keys and values, into a new array, so
  /// the sub's array is a copy whatever it is passed. Scalars alone make the list in place; anything
  /// flattened goes through a function of the module that takes every argument once, in its order.
  /// </summary>
  private IrExpr Slurped(List<IrExpr> arguments, IrType list) {
    var element = list.Element!;
    if (!arguments.Any(Flattens))
      return new IrCollection(IrCollectionOp.ListOf, list, [.. arguments.Select(argument => this.ToType(argument, element))]);
    var name = "PerlSlurp_" + string.Join('_', arguments.Prepend(new IrNone(list)).Select(argument => new string([.. argument.Type.ToString().Select(c => char.IsLetterOrDigit(c) ? c : '_')])));
    return this.CallGenerated(name, () => {
      var parameters = arguments.Select((argument, index) => new IrLocal($"a{index}", argument.Type)).ToList();
      var result = new IrLocal("items", list);
      var locals = new List<IrLocal> { result };
      IrStmt Add(IrExpr item) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(result), this.ToType(item, element)]));
      var body = new List<IrStmt> { new IrDeclare(result, new IrCollection(IrCollectionOp.ListNew, list, [])) };
      foreach (var parameter in parameters) {
        var type = parameter.Type;
        if (!Flattens(new IrLocalRef(parameter))) {
          body.Add(Add(new IrLocalRef(parameter)));
          continue;
        }
        IrExpr source = type.IsArray ? new IrCollection(IrCollectionOp.ListFromArray, IrType.List(type.Element!), [new IrLocalRef(parameter)]) : new IrLocalRef(parameter);
        var map = type.Kind == IrTypeKind.Map;
        var key = new IrLocal($"k{locals.Count}", map ? type.Key! : type.Element!);
        var value = map ? new IrLocal($"v{locals.Count}", type.Element!) : null;
        locals.Add(key);
        if (value is not null)
          locals.Add(value);
        IrStmt[] adds = value is null ? [Add(new IrLocalRef(key))] : [Add(new IrLocalRef(key)), Add(new IrLocalRef(value))];
        body.Add(new IrForEachCollection(source, EnumerationMode.Checked, key, value, new IrBlock(adds)));
      }
      body.Add(new IrReturn(new IrLocalRef(result)));
      return new IrFunction(name, false, list, parameters, locals, new IrBlock(body));
    }, [.. arguments]);
  }

  /// <summary>Whether perl flattens an argument into the list it passes: an array or a hash, not a scalar.</summary>
  private static bool Flattens(IrExpr argument) => argument.Type is { IsList: true } or { IsArray: true } or { Kind: IrTypeKind.Map };

  /// <summary>
  /// A call with more arguments than the sub unpacks (#1765): perl passes them in <c>@_</c>, which the
  /// sub reads no further, so they are evaluated in their order, after the others, for their effects
  /// and dropped. A function of the module takes every argument and calls the sub with its own.
  /// </summary>
  private IrCall CallDroppingExtras(string target, IrType result, List<IrExpr> passed, List<IrExpr> extra) {
    var name = $"{target}__dropping_" + string.Join('_', extra.Select(argument => new string([.. argument.Type.ToString().Select(c => char.IsLetterOrDigit(c) ? c : '_')])));
    return this.CallGenerated(name, () => {
      var parameters = passed.Concat(extra).Select((argument, index) => new IrLocal($"a{index}", argument.Type)).ToList();
      var call = new IrCall(target, result, [.. parameters.Take(passed.Count).Select(parameter => (IrExpr)new IrLocalRef(parameter))]);
      IrStmt[] body = result == IrType.Void ? [new IrExprStmt(call), new IrReturn(null)] : [new IrReturn(call)];
      return new IrFunction(name, false, result, parameters, [], new IrBlock(body));
    }, [.. passed, .. extra]);
  }

  /// <summary>The name of a called sub as perl's symbol table holds it: qualified by the current package, <c>main</c> left out.</summary>
  private string QualifiedCallee(string name) {
    if (name.StartsWith("main::", StringComparison.Ordinal))
      return name[6..];
    if (name.Contains("::", StringComparison.Ordinal))
      return name;
    return this._currentPackage == "main" ? name : $"{this._currentPackage}::{name}";
  }

  private static IrExpr DefaultExpr(IrType type) {
    if (type.IsVariant) return Undefined();
    if (type == IrType.Bool) return new IrConst(IrType.Bool, 0);
    if (type.IsFloat) return new IrConst(type, 0);
    if (type.IsInteger) return new IrConst(type, 0);
    if (type == IrType.String) return new IrStrConst("");
    if (type.IsOptional) return new IrNone(type);
    // An array not passed is empty, not missing (#2001).
    if (type.IsList) return new IrCollection(IrCollectionOp.ListNew, type, []);
    if (type.IsNullable) return new IrNull(type);
    return new IrCollection(IrCollectionOp.MapNew, type, []);
  }

  private IrExpr ToType(IrExpr value, IrType target) {
    if (value.Type == target)
      return value;
    if (target.IsVariant)
      return this.Boxed(value);
    if (value.Type.IsVariant)
      return this.Unboxed(value, target);
    if (target.IsOptional && value.Type == target.Underlying)
      return new IrSome(value);
    // A number of another width into an attribute that may hold undef (#1896).
    if (target.IsOptional && !value.Type.IsOptional && value.Type.IsNumeric && target.Underlying!.IsNumeric)
      return new IrSome(this.ToType(value, target.Underlying));
    if (value.Type.IsOptional && value.Type.Underlying == target)
      return new IrCoalesce(value, DefaultExpr(target));
    if (value.Type == IrType.Bool && target.IsInteger)
      return new IrConditional(value, new IrConst(target, 1), new IrConst(target, 0));
    if (target == IrType.Bool)
      return this.Truth(value);
    // A number with a fraction where only integers are held, an element of an array of integers that
    // `/=` divides: perl keeps the fraction, which the element cannot.
    if (value.Type.IsFloat && target.IsInteger)
      throw this.Fail(PerlFrontend.ScalarUnsupported, $"storing {value.Type} where {target} is held");
    if (value.Type.IsNumeric && target.IsNumeric)
      return PerlBounds.Promote(value, target);
    throw this.Fail(PerlFrontend.ScalarUnsupported, $"converting {value.Type} to {target}");
  }

  private IrExpr Truth(IrExpr value) {
    if (value.Type == IrType.Bool)
      return value;
    if (value.Type.IsVariant)
      return new IrCall(PerlHelpers.Truthy, IrType.Bool, [value]);
    if (value.Type.IsOptional)
      return new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(value));
    if (value.Type.IsNullable && value.Type != IrType.String)
      return new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(value));
    if (value.Type == IrType.String) {
      var len = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [value]);
      var notEmpty = new IrBinary(IrBinaryOp.NotEqual, len, new IrConst(IrType.I32, 0));
      var notZero = new IrUnary(IrUnaryOp.LogicalNot, new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [value, new IrStrConst("0")]));
      return new IrBinary(IrBinaryOp.LogicalAnd, notEmpty, notZero);
    }
    if (value.Type.IsList)
      return new IrBinary(IrBinaryOp.NotEqual, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [value]), new IrConst(IrType.I32, 0));
    if (value.Type.IsArray)
      return new IrBinary(IrBinaryOp.NotEqual, new IrArrayLength(value), new IrConst(IrType.I32, 0));
    return new IrBinary(IrBinaryOp.NotEqual, value, new IrConst(value.Type, 0));
  }

  private Refusal Fail(DiagnosticDescriptor descriptor, string detail, string? extra = null, string? cause = null)
    => new(descriptor, detail, this._line, extra, cause);

  private sealed class LoopContext(string? label, bool isDoWhile) {
    public string? Label { get; } = label;
    public bool IsDoWhile { get; } = isDoWhile;
    public IrLocal? BreakFlag { get; set; }
    public IrLocal? ContinueFlag { get; set; }
  }

  /// <summary>
  /// An array declared with elements of one kind is given elements of another (#1977): the lowering runs
  /// again with the array holding scalars of any kind, as the fixpoint of ADR 0300 widens a place.
  /// </summary>
  /// <remarks>
  /// Every place that declares an array declares a widened one with scalars of any kind, so a run never
  /// widens the same array twice and the runs end.
  /// </remarks>
  private sealed class WidenArray(PerlLexical array) : Exception {
    public PerlLexical Array { get; } = array;
  }

  private sealed class Refusal(DiagnosticDescriptor descriptor, string detail, int line, string? extra = null, string? cause = null) : Exception(detail) {
    public DiagnosticDescriptor Descriptor { get; } = descriptor;
    public string Detail { get; } = detail;
    public int Line { get; } = Math.Max(1, line);
    public string? Extra { get; } = extra;
    public string? Cause { get; } = cause;
  }

}
