using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>A point where the imported code is known to behave differently from the JavaScript it came from.</summary>
/// <param name="Id">The stable name of the difference, for example <c>js-oob-read</c>.</param>
/// <param name="Description">What JavaScript does and what the imported code does instead.</param>
public sealed record ImportCaveat(string Id, string Description);

/// <summary>Why a parameter, a local or a result has its type.</summary>
/// <param name="Function">The function.</param>
/// <param name="Role"><c>parameter</c>, <c>local</c> or <c>result</c>.</param>
/// <param name="Name">The name of the parameter or local; empty for the result.</param>
/// <param name="Type">The type in the IR.</param>
/// <param name="Evidence">The expression that decided the type - the first one whose value made it what it is - or what did when it was none.</param>
/// <param name="Line">The line of the evidence, 1-based.</param>
/// <param name="Column">The column of the evidence, 1-based.</param>
public sealed record TypeExplanation(string Function, string Role, string Name, IrType Type, string Evidence, int Line, int Column) {

  /// <summary>The explanation as the command line prints it.</summary>
  public override string ToString()
    => $"{this.Function}: {this.Role}{(this.Name.Length == 0 ? "" : " " + this.Name)}: {this.Type} from '{this.Evidence}' at ({this.Line},{this.Column})";

}

/// <summary>What importing a source file produced: a module, or the reasons there is none.</summary>
/// <param name="Module">The imported module, or <see langword="null"/> when there are diagnostics.</param>
/// <param name="Diagnostics">Why the source was refused; empty when <paramref name="Module"/> is set.</param>
/// <param name="Caveats">The known differences of the module, each at most once; empty without a module.</param>
/// <param name="Explanations">Why every parameter, local and result of the module has its type, function by function in source order; empty without a module.</param>
public sealed record ImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<ImportCaveat> Caveats, IReadOnlyList<TypeExplanation> Explanations);

/// <summary>
/// Imports JavaScript without requiring a type anywhere. Every number is a double, computed exactly
/// as ECMA-262 computes it; a variable, a parameter or a result is an integer where the program
/// itself proves it - where every value that reaches it comes from a bitwise operator,
/// <c>&gt;&gt;&gt; 0</c>, <c>Math.imul</c>, a typed array, or a sum under a coercion. JSDoc states the
/// contract of a parameter where there is one. Nothing is taken from a name or from typical usage.
/// <para>
/// Only the functions are read, and the constants that enclose them. What a file does when it is
/// loaded - assigning a function to another name, replacing one - is not looked at, and a function
/// that uses anything but its parameters, its locals, those constants and other functions of the
/// file is refused.
/// </para>
/// </summary>
public static partial class JavaScriptFrontend {

  /// <summary>The code for a syntax error the parser reports.</summary>
  public const string SyntaxError = "PLY1100";

  /// <summary>The registered diagnostic of <see cref="SyntaxError"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SyntaxErrorDescriptor = new(SyntaxError, DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "javascript.syntax");

  /// <summary>The code for a parameter or a result without a supported JSDoc type.</summary>
  public const string MissingType = "PLY1101";

  /// <summary>The registered diagnostic of <see cref="MissingType"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MissingTypeDescriptor = new(MissingType, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "javascript.types");

  /// <summary>The code for a construct outside the supported subset.</summary>
  public const string Unsupported = "PLY1102";

  /// <summary>The registered diagnostic of <see cref="Unsupported"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedDescriptor = new(Unsupported, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "javascript.subset");

  /// <summary>The code for a <c>BigInt</c> whose value nothing bounds, so that no type of the IR holds it.</summary>
  public const string NotBounded = "PLY1103";

  /// <summary>The registered diagnostic of <see cref="NotBounded"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NotBoundedDescriptor = new(NotBounded, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "javascript.bigint-bounds");

  /// <summary>The code for an export name that no function of the file has.</summary>
  public const string UnknownExport = "PLY1104";

  /// <summary>The registered diagnostic of <see cref="UnknownExport"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnknownExportDescriptor = new(UnknownExport, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "javascript.export");

  /// <summary>The code for a variable, a parameter or a result that values of two kinds reach.</summary>
  public const string MixedKinds = "PLY1105";

  /// <summary>The registered diagnostic of <see cref="MixedKinds"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MixedKindsDescriptor = new(MixedKinds, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "javascript.mixed-kinds");

  /// <summary>The code for a variable declared without a value that may be read before it is assigned.</summary>
  public const string ReadBeforeAssignment = "PLY1106";

  /// <summary>The registered diagnostic of <see cref="ReadBeforeAssignment"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ReadBeforeAssignmentDescriptor = new(ReadBeforeAssignment, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "javascript.definite-assignment");

  /// <summary>The code of the warning that a CommonJS or UMD module exports a value the translation leaves out (#3783).</summary>
  public const string DroppedExport = "PLY1108";

  /// <summary>The registered diagnostic of <see cref="DroppedExport"/>: a warning, the import goes on.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor DroppedExportDescriptor = new(DroppedExport, DiagnosticSeverity.Warning, null, "{0}", "javascript.export");

  /// <summary>
  /// The code of the warning that a write is made as written although outside code may pass a frozen Array into the place it writes, where
  /// JavaScript throws: the target does not type the frozen boundary read-only (#3753). A frozen Array the translation itself passes there
  /// stays a refusal.
  /// </summary>
  public const string UnenforcedFreeze = "PLY1109";

  /// <summary>The registered diagnostic of <see cref="UnenforcedFreeze"/>: a warning, the translation goes on.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnenforcedFreezeDescriptor = new(UnenforcedFreeze, DiagnosticSeverity.Warning, null, "{0}", "javascript.frozen-boundary");

  /// <summary>
  /// The code for a thrown value that is no <c>Error</c> where something observes it: a catch that reads
  /// it, or the caller it can leave the function to. A property of the data flow, not of a construct.
  /// </summary>
  public const string NonErrorThrow = "PLY1107";

  /// <summary>The registered diagnostic of <see cref="NonErrorThrow"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NonErrorThrowDescriptor = new(NonErrorThrow, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "javascript.non-error-throw");

  /// <summary>
  /// The caveat of a module that accesses array elements where the imported code does not do what
  /// JavaScript does outside the array: at anything but the index of an element JavaScript reads
  /// <c>undefined</c>, the imported code traps or drops the fraction. A read whose value meets
  /// <c>ToInt32</c>, <c>ToUint32</c> or <c>ToNumber</c> directly and a store into a typed array do what
  /// JavaScript does and need no caveat (#1367).
  /// </summary>
  public const string OutOfRangeAccess = "js-oob-read";

  /// <summary>
  /// The caveat of a module that divides integers where the imported code traps: by zero JavaScript
  /// yields infinity or <c>NaN</c>, and the one quotient that does not fit wraps. A division of doubles
  /// has no such difference, and nor has a quotient or remainder of 32-bit integers under a coercion
  /// whose divisor is evaluated after an operand without an effect (#1367): it is 0 for a divisor of 0.
  /// </summary>
  public const string DivisionByZero = "js-div-zero";

  /// <summary>
  /// The caveat of a module with a parameter that has no JSDoc type and is an integer because the
  /// function reads it under a coercion only: JavaScript coerces whatever number a caller passes,
  /// the imported function takes the integer.
  /// </summary>
  public const string IntegerParameter = "js-param-integer-inferred";

  /// <summary>
  /// The caveat that names the frozen Arrays the module lets out and the writes made on the promise that the target types them read-only
  /// at the boundary (#3753); a target that does not makes those writes and warns of each.
  /// </summary>
  public const string FrozenBoundaryCaveat = "js-frozen-boundary";

  /// <summary>
  /// The marks of the frozen boundary of a lowered module, or <see langword="null"/> where a marked place has no counterpart in it.
  /// </summary>
  private static IrFrozenBoundary? FrozenBoundary(IrModule module, TypeInference inference, Dictionary<Candidate, IrFunction> functions,
      Dictionary<Candidate, List<IrFunction>> shapes, IEnumerable<ClassModel> classes, IEnumerable<Variable> state, IEnumerable<ModuleConstant> constants) {
    var marked = inference.FrozenAtBoundary;
    if (marked.Count == 0 && inference.BoundaryWrites.Count == 0)
      return IrFrozenBoundary.None;

    var found = new HashSet<object>(ReferenceEqualityComparer.Instance);
    var fields = new List<IrField>();
    foreach (var field in classes.SelectMany(owner => owner.Fields).Where(field => marked.Contains(field.Variable)))
      if (field.Ir is not { } ir)
        found.Add(field.Variable);
      else if (IrFrozenBoundary.Holds(ir.Type) && found.Add(field.Variable))
        fields.Add(ir);

    var globals = new List<IrGlobal>();
    foreach (var variable in state.Concat(classes.SelectMany(owner => owner.Statics.Values)).Where(marked.Contains))
      if (variable.Global is not { } global)
        found.Add(variable);
      else if (IrFrozenBoundary.Holds(global.Type) && found.Add(variable))
        globals.Add(global);

    var tables = new List<IrModuleConst>();
    foreach (var constant in constants.Where(marked.Contains))
      if (!module.Constants.Contains(constant.Constant))
        found.Add(constant);
      else if (constant.Constant.Type.IsArray && found.Add(constant))
        tables.Add(constant.Constant);

    var names = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var results = new List<string>();
    // What the translation does not hold - a function, a field, a variable or a constant nothing lowered - lets nothing out of it.
    foreach (var model in marked.OfType<FunctionModel>())
      if (!functions.TryGetValue(model.Candidate, out var function) || !names.TryGetValue(function.Name, out var kept))
        found.Add(model);
      else if (IrFrozenBoundary.Holds(kept.ReturnType)) {
        found.Add(model);
        results.AddRange(shapes.GetValueOrDefault(model.Candidate, []).Select(copy => copy.Name).Prepend(function.Name).Where(names.ContainsKey));
      }

    return marked.All(found.Contains) ? new IrFrozenBoundary(fields, globals, tables, [.. results.Distinct()], [.. inference.BoundaryWrites]) : null;
  }

  /// <summary>
  /// The caveat of a module with a parameter that has no JSDoc type and is used as an array: it has
  /// the type of the arrays the file itself passes to it, which is what a caller has to pass as well.
  /// </summary>
  public const string ArrayParameter = "js-param-array-inferred";

  private static readonly ImportCaveat _outOfRangeAccess = new(
    OutOfRangeAccess,
    "at an index that is not the integer of an element JavaScript reads undefined, lets an Array grow, and an element of new Array(n) "
    + "that was never stored is undefined; where such a value is returned, stored into an Array or computed with before a coercion, "
    + "and where an element is stepped or compounded, the imported code traps with 'index out of range' or 'integer overflow', takes "
    + "an index that is a double without its fraction and reads 0, or the empty string for an element of strings (a read directly under ToInt32, ToUint32 or ToNumber and a store "
    + "into a typed array behave as in JavaScript)");

  /// <summary>The caveat of a module whose sort comparator returns a double, which a NaN makes inconsistent.</summary>
  public const string SortOrder = "js-sort-order";

  /// <summary>The caveat of a module that throws a string out of a function, which its caller receives as an Error of that message (#1365).</summary>
  public const string ThrowsTextCaveat = "js-throw-string";

  private static readonly ImportCaveat _throwsText = new(
    ThrowsTextCaveat,
    "a string thrown out of a function reaches its caller as the string itself in JavaScript; the imported code throws an Error, whose message is the string");

  /// <summary>
  /// The caveat of a module that stores a whole double - <c>parseInt</c> of a short text of proven
  /// digits - where JSDoc states integers (#1413): a NaN, which an Array keeps, traps instead.
  /// </summary>
  public const string NaNStore = "js-nan-store";

  private static readonly ImportCaveat _nanStore = new(
    NaNStore,
    "a value proven a NaN or an integer, such as parseInt of an empty text of digits, is stored where JSDoc states integers: JavaScript "
    + "keeps the NaN, the imported code traps with 'integer overflow'");

  /// <summary>
  /// The caveat of a module that stores an exact integer - a sum, a difference, a product of integers,
  /// <c>Math.min</c> or <c>max</c> of them - where JSDoc states an integer type that may not hold it (#1416):
  /// JavaScript keeps the value as it is, the translation traps.
  /// </summary>
  public const string StatedInteger = "js-stated-integer";

  private static readonly ImportCaveat _statedInteger = new(
    StatedInteger,
    "an integer computed with +, -, * or Math.min/max is stored or passed where JSDoc states an integer type: JavaScript "
    + "keeps a value outside that type as it is, the imported code traps with 'integer overflow'");

  /// <summary>
  /// The caveat of a module that stores a Number that may have a fraction - a quotient, a square root -
  /// where JSDoc states an integer type: JavaScript keeps the number as it is, the translation checks it.
  /// </summary>
  public const string StatedFraction = "js-stated-fraction";

  /// <summary>
  /// The caveat of an Array another place may hold that reaches a list (#2571): the translation copies it into the list, so a
  /// write through the list is not seen through the Array, and the other way round, where JavaScript has the one object.
  /// </summary>
  public const string ArrayCopy = "js-array-copy";

  private static readonly ImportCaveat _arrayCopy = new(
    ArrayCopy,
    "an Array another place may hold reaches a variable, a parameter or a field that grows as a list, or one that holds wider numbers "
    + "than the Array: the imported code copies it into the list or the wider array, so a write through one is not seen through the "
    + "other, where JavaScript has the one Array");

  /// <summary>
  /// The caveat of a module that calls <c>localeCompare</c> (#3007): the translation has the collation of ASCII only, so a string
  /// beyond it raises a <c>NotSupportedException</c> where JavaScript returns its order.
  /// </summary>
  public const string LocaleCompareCaveat = "js-locale-compare";

  private static readonly ImportCaveat _localeCompare = new(
    LocaleCompareCaveat,
    "localeCompare is ICU's root collation of ASCII strings: where either string holds a code unit beyond U+007F JavaScript returns "
    + "its order, the imported code raises a NotSupportedException; a default locale that orders ASCII otherwise than root, such as "
    + "da or lt, gives JavaScript another order");

  private static readonly ImportCaveat _statedFraction = new(
    StatedFraction,
    "a number that may have a fraction, such as a quotient, is stored or passed where JSDoc states an integer type: JavaScript "
    + "keeps a fraction or a NaN as it is, the imported code raises a RangeError there and traps with 'integer overflow' outside the type");

  private static readonly ImportCaveat _sortOrder = new(
    SortOrder,
    "a sort comparator returns a double: for inputs that make it inconsistent, such as a NaN, ECMA-262 leaves the order to the engine, the translation fixes the one of its stable merge sort");

  private static readonly ImportCaveat _divisionByZero = new(
    DivisionByZero,
    "an integer division or remainder by zero is Infinity or NaN in JavaScript, -2147483648 / -1 wraps and a BigInt division by zero "
    + "throws a RangeError; where the remainder of two non-negative integers is no operand of a coercion, where the dividend under a "
    + "coercion has an effect, and for BigInts, the imported code traps with 'divide by zero' and 'integer overflow'");

  /// <summary>
  /// JavaScript's semantics table (#1639, ADR 0300 decision 4): the element an operator gives on
  /// operands of known kinds, the <c>TypeError</c> it may raise and the typed IR of the pairs that have
  /// one, over the helpers of <see cref="Polypiler.Core.Frontends.JavaScript.Semantics.JsHelpers"/>, which the shared de-dynamicization
  /// reads for a module whose <see cref="IrModule.DynamicSemantics"/> names it.
  /// </summary>
  public static Polypiler.Core.Analysis.Dynamic.IDynamicSemantics Semantics => Polypiler.Core.Frontends.JavaScript.Semantics.JsSemantics.Instance;

  /// <summary>Imports one JavaScript source file, a script or a module.</summary>
  /// <param name="path">The name of the file, used in diagnostics; its stem names the module.</param>
  /// <param name="source">The text of the file.</param>
  /// <param name="exports">
  /// The functions to import, together with every function they call; the named ones become the
  /// public functions of the module. Without it, or with no name in it, every function of the file
  /// must import.
  /// </param>
  /// <param name="read">
  /// Reads a file the source requires - its text, or <see langword="null"/> when there is none - or
  /// <see langword="null"/> to import the file alone. With it a module that requires others, a UMD
  /// factory, a wrapper that assigns <c>module.exports</c> or a CommonJS file, is imported together
  /// with the files it requires (<see cref="Modules.ModuleGraph"/>), and diagnostics point into the
  /// file they are about.
  /// </param>
  /// <param name="contracts">
  /// Whether a JSDoc integer type of a parameter is a contract the calls of the file are checked against, trapping
  /// where they pass more, rather than a hint the parameter widens past to hold what they pass (#2450, ADR 0300).
  /// </param>
  /// <returns>The module, or the diagnostics that explain why there is none.</returns>
  public static ImportResult Import(string path, string source, IReadOnlyCollection<string>? exports = null, System.Func<string, string?>? read = null, bool contracts = false) {
    if (read is null)
      return Imported(path, source, exports, 0, contracts);

    var linked = Modules.ModuleGraph.Link(path, source, read, out var problems);
    if (problems.Count > 0)
      return Refused(problems);
    if (linked is null)
      return Imported(path, source, exports, 0, contracts);

    var result = Imported(path, linked.Text, exports, linked.Files[^1].FirstLine, contracts, linked.Exported, linked.HandedOut);
    // The writes made on the promise of a read-only boundary point into the files they stand in, as every other diagnostic (#3753).
    if (result.Module is { FrozenBoundary.Writes.Count: > 0 } module) {
      var located = module with { FrozenBoundary = module.FrozenBoundary with { Writes = [.. module.FrozenBoundary.Writes.Select(linked.Locate)] } };
      result = result with {
        Module = located,
        Caveats = [.. result.Caveats.Select(caveat => caveat.Id == FrozenBoundaryCaveat ? caveat with { Description = IrFrozenBoundary.Describe(located) } : caveat)]
      };
    }

    return result with { Diagnostics = [.. linked.Warnings, .. result.Diagnostics.Select(linked.Locate)] };
  }

  private static ImportResult Imported(string path, string source, IReadOnlyCollection<string>? exports, int entryLine, bool contracts, IReadOnlyCollection<string>? exported = null, IReadOnlyCollection<string>? handedOut = null) {
    var comments = new List<Comment>();
    if (Parse(source, comments, out var failure) is not { } parsed)
      return Refused([SyntaxErrorDescriptor.At(failure!.Description, path, failure.LineNumber, failure.Column + 1)]);

    // The probes of the host are decided as node decides them (#2687), the calls of a global nothing defines throw as node's (#4161), and
    // so do the stores to the name of a class in strict code (#2822).
    var program = Tuples.Rewrite(UndefinedGlobals.Rewrite(ReadOnlyNames.Rewrite(HostProbes.Rewrite(ArrayCalls.Rewrite(parsed)), source)));

    if (exports is { Count: 0 })
      exports = null;

    // A function the file does not export that its calls pass values of two kinds is imported once more with a copy per kind.
    // Each import with copies may group their calls again, a few times at most (#2647).
    // The values of the variables of the module a call computes when it loads, which an import folds, are constants of the next (#2754).
    var folded = new Dictionary<string, object>();
    // The functions whose JSDoc int32 parameters the calls widen are imported once more with an int32 copy each (#3410).
    var guarded = new Dictionary<IFunction, IReadOnlySet<(int Parameter, string Key)>>();
    ImportResult Run(Dictionary<CallSite, (IFunction Function, int Copy)> given, bool regroup, out Dictionary<CallSite, (IFunction Function, int Copy)> wanted) {
      var run = Imported(path, source, program, comments, exports, entryLine, contracts, exported ?? [], handedOut ?? [], given, regroup, folded, guarded, out wanted, out var computed, out var guards);
      if (guards.Count > 0) {
        guarded = guards;
        return Run(given, regroup, out wanted);
      }

      if (computed.Count == 0)
        return run;

      folded = computed;
      return Imported(path, source, program, comments, exports, entryLine, contracts, exported ?? [], handedOut ?? [], given, regroup, folded, guarded, out wanted, out _, out _);
    }

    var result = Run([], true, out var copies);
    for (var round = 1; copies.Count > 0; ++round)
      result = Run(copies, round < CopyRounds, out copies);

    return result;
  }

  /// <summary>How many imports with copies may group their calls again (#2647); the last one takes the copies it is given.</summary>
  private const int CopyRounds = 3;

  /// <summary>
  /// Imports a parsed file, with a copy of a function for every call <paramref name="copies"/> names;
  /// without copies, says which calls of a function that is no member of a class and that the file
  /// does not export pass values of other kinds than its other calls - each kind then gets a copy,
  /// and the file has to be imported again.
  /// </summary>
  private static ImportResult Imported(string path, string source, Program program, List<Comment> comments, IReadOnlyCollection<string>? exports, int entryLine, bool contracts,
      IReadOnlyCollection<string> exported, IReadOnlyCollection<string> handedOut, Dictionary<CallSite, (IFunction Function, int Copy)> copies, bool regroup, Dictionary<string, object> folded, IReadOnlyDictionary<IFunction, IReadOnlySet<(int Parameter, string Key)>> guarded,
      out Dictionary<CallSite, (IFunction Function, int Copy)> wanted, out Dictionary<string, object> computed, out Dictionary<IFunction, IReadOnlySet<(int Parameter, string Key)>> guards) {
    wanted = [];
    computed = [];
    guards = [];
    var errors = new ErrorLibrary(program);
    var collector = new FunctionCollector(source, comments) { Errors = errors, EntryLine = entryLine, Exports = handedOut };
    var candidates = collector.Collect(program);
    var redirects = Copies(candidates, copies, candidate => exports is null ? candidate.IsPublic : exports.Contains(candidate.Name));
    // The copies by the constant key the calls pass (#2955), named after the key: the copies by kind are named after their types below.
    var keyCopies = KeyCopies(candidates, program, redirects);
    var guardedCopies = GuardedCopies(candidates, guarded);
    var constants = collector.Constants;
    var classes = collector.Classes;
    var enums = collector.EnumObjects;
    var inference = new TypeInference(path, source, candidates, constants.ToDictionary(constant => constant.Name)) {
      // A native error is a class wherever no class of the file has its name.
      Classes = classes.GroupBy(owner => owner.Name).Select(group => group.First())
        .Concat(errors.ByName.Values.Where(error => classes.All(owner => owner.Name != error.Name))).ToDictionary(owner => owner.Name),
      Redirects = keyCopies.Count == 0 ? redirects : redirects.Concat(keyCopies).ToDictionary(),
      GuardedCopies = guardedCopies.ToDictionary(entry => entry.Value, entry => entry.Key),
      Enums = enums.ToDictionary(named => named.Name),
      Typedefs = Typedefs.Read(program, source, comments),
      Contracts = contracts,
      Exported = exported
    };
    var globals = collector.Globals;
    var aliases = collector.Aliases;
    inference.DeclareGlobals(globals, program, aliases.ToDictionary(alias => alias.Name, alias => alias.Variable));
    var diagnostics = new List<Diagnostic>();
    List<Candidate> chosen;
    if (exports is null) {
      chosen = candidates;
      // What a file does when it loads is no function of its own: a file of nothing else has none (#3710), unless it hands out values (#4140).
      if (candidates.All(candidate => candidate == collector.Initializer) && classes.Count == 0 && enums.Count == 0
          && !globals.Any(global => global.IsExported) && !constants.Any(constant => constant.Constant.IsPublic))
        return Refused([UnsupportedDescriptor.At("'a file without a function' is not supported yet", path, 1, 1)]);
    } else {
      chosen = [];
      foreach (var name in exports) {
        if (candidates.Find(candidate => candidate.Name == name) is { } candidate)
          chosen.Add(candidate);
        else
          diagnostics.Add(UnknownExportDescriptor.At($"the file has no function '{name}' to export", path, 1, 1));
      }

      // A class is imported whole, whichever of its members the functions exported use; so is what the module does when it is loaded.
      // A constructor function an object holds is imported where a function makes its objects, as the object's functions are (#2521).
      chosen.AddRange(candidates.Where(candidate => (candidate.Class is { Path: null } || candidate == collector.Initializer) && !chosen.Contains(candidate)));
    }

    // An int32 copy is imported with the function it copies (#3410).
    chosen.AddRange(guardedCopies.Where(entry => chosen.Contains(entry.Value) && !chosen.Contains(entry.Key)).Select(entry => entry.Key));

    // With an export list the functions the named ones call are imported too; the types are found for all of them together.
    var models = inference.Solve(chosen, candidate => candidate != collector.Initializer && (exports is null ? candidate.IsPublic : exports.Contains(candidate.Name)));
    classes = [.. classes.Where(type => type.Path is null || models.Exists(model => model.Candidate == type.Constructor))];
    if (guarded.Count == 0 && Guards(inference, models, copies.Values.Select(entry => entry.Function).ToHashSet()) is { Count: > 0 } found) {
      guards = found;
      return Refused([]);
    }

    if (copies.Count == 0 && Wanted(inference, models) is { Count: > 0 } split) {
      wanted = split;
      return Refused([]);
    }

    // The copies may tell apart arrays the first pass saw joined: their calls are grouped again, and the file imported again (#2647).
    // So may the calls the copies make, of copies of their own (#2839).
    if (regroup && copies.Count > 0 && (Regrouped(inference, models, copies) is { Count: > 0 } grouped ? grouped : Cascaded(inference, models, copies)) is { Count: > 0 } regrouped) {
      wanted = regrouped;
      return Refused([]);
    }

    // A struct is named after the first variable, in source order, that holds a value of it, and
    // only where none does after the first array of it.
    var variables = models.SelectMany(model => model.Parameters.Concat(model.Locals)).OrderBy(variable => variable.Declaration.Start).ToList();
    foreach (var elements in new[] { false, true })
      foreach (var variable in variables)
        inference.Shapes.Prefer(variable.Type, variable.Name, elements);

    inference.Shapes.Seal();
    // The classes synthesized for literals and extended objects are classes of the module (#1388).
    classes = [.. classes, .. inference.Shapes.Classes.Made];
    // The signatures of the function values name the structs of their records, which exist from here on (#1377).
    inference.Sign(models);
    // The class of every typedef JSDoc names is a class of the module (#1409).
    classes = [.. classes, .. inference.Typedefs.Used];
    // A field of Arrays and typed arrays that Array.isArray tells apart carries the kind of its value (#2792).
    inference.Kinds.Mark(models, inference);
    diagnostics.AddRange(inference.Kinds.Refused.Select(refused => inference.Diagnose(refused.Node, UnsupportedDescriptor, $"'{refused.What}' is not supported yet")));
    Classes.Declare(classes, inference, diagnostics);
    // A class that hides a method of its base matters where the module may hold its objects: it, or a class below it, is made or exported (#2371).
    var made = Made(program);
    bool Makes(ClassModel type) => made is null || made.Contains(type.Name);
    bool Holds(ClassModel type) => type.IsPublic || Makes(type);
    bool Held(ClassModel type) => classes.Any(other => other.Lineage.Contains(type) && Holds(other));
    var lowering = new Lowering(inference) {
      ModuleInitializer = collector.Initializer, Folded = folded, Hiders = [.. classes.SelectMany(type => type.Members).Where(member => member.Hides is not null && Held(member.Class!))],
      MayHold = Holds, Makes = Makes, Program = program
    };
    // What the module does when it is loaded runs, whether or not its functions have state it could change (#3710), up to a statement that throws (#2822).
    var initializer = collector.Initializer;

    ModuleState.KeepCopies(globals, collector.CopiedNames(program), models.Where(model => model.Candidate != initializer));
    var state = ModuleState.Lower(program, globals, models, inference.Initializers, lowering, diagnostics, classes.SelectMany(owner => owner.Statics.Values),
      initializer is null ? collector.ClassStatements : [.. collector.ClassStatements, .. collector.Effects, .. program.Body.Where(statement => statement.Start > collector.Throwing?.Start)]);
    if (diagnostics.Count > 0)
      return Refused(diagnostics.OrderBy(diagnostic => diagnostic.Line).ThenBy(diagnostic => diagnostic.Column).ToList());

    var functions = new Dictionary<Candidate, IrFunction>();
    // A nested function is lowered inside the function it stands in. An int32 copy nothing lowers is not made, and refuses nothing (#3410).
    foreach (var model in models.Where(model => !model.Candidate.IsNested))
      if (lowering.Function(model, guardedCopies.ContainsKey(model.Candidate) ? [] : diagnostics) is { } function)
        functions[model.Candidate] = function;

    // An int32 copy that lowers to less is called by a guard, which the calls of the module call; any other is dropped (#3410).
    var guardFunctions = new Dictionary<Candidate, IrFunction>();
    var guardNames = new Dictionary<string, (string Copy, string Guard)>();
    foreach (var (copy, original) in guardedCopies)
      if (functions.TryGetValue(copy, out var copied) && functions.TryGetValue(original, out var function))
        if (Alike(inference.ModelOf(original), inference.ModelOf(copy)) && Guarded(function, copied, GuardName(original.Name, "Guarded", source), GuardName(original.Name, "Bounded", source)) is var (kept, guard)) {
          functions[copy] = kept;
          guardFunctions[original] = guard;
          guardNames[function.Name] = (kept.Name, guard.Name);
        } else {
          functions.Remove(copy);
        }

    // The copies of functions called from outside for the calls of the file that leave arguments out, each after its function (#2828).
    var shapes = new Dictionary<Candidate, List<IrFunction>>();
    while (lowering.NextShape() is var (shaped, given))
      if (lowering.Function(shaped, diagnostics, given) is { } copy)
        (shapes.TryGetValue(shaped.Candidate, out var shapedCopies) ? shapedCopies : shapes[shaped.Candidate] = []).Add(copy);

    if (diagnostics.Count > 0)
      return Refused(diagnostics.OrderBy(diagnostic => diagnostic.Line).ThenBy(diagnostic => diagnostic.Column).ToList());

    // Before a fold, which leaves no call of what reads an alias too early.
    ModuleState.CheckAliases(state, models, inference.Initializers, aliases,
      candidate => functions.TryGetValue(candidate, out var function) ? shapes.GetValueOrDefault(candidate, []).Prepend(function) : [], [.. functions.Values, .. shapes.Values.SelectMany(copy => copy), .. lowering.Callbacks],
      classes, lowering, diagnostics);
    if (diagnostics.Count > 0)
      return Refused(diagnostics);

    // A variable of the module a call of the file computes when it loads is the constant it computes, where it folds: the file is then
    // imported again with those constants (#2754). An array no fold sizes is refused.
    if (folded.Count == 0 && state.Count > 0) {
      var available = functions.Values.Concat(lowering.Callbacks).GroupBy(function => function.Name).ToDictionary(group => group.Key, group => group.First());
      if (ModuleState.Fold(state, lowering, available) is { Count: > 0 } values) {
        computed = values;
        return Refused([]);
      }
    }

    if (lowering.Unsized.Count > 0)
      return Refused([.. lowering.Unsized.Select(lowering.UnsizedRefusal)]);

    // The module's initializer assigns the variables whose initializers are not static, in source order (#2641).
    IrFunction? assigning = null;
    if (lowering.Deferred.Count > 0) {
      assigning = ModuleState.Assigning(initializer is null ? null : functions[initializer], lowering, candidates.Select(candidate => candidate.Name).Concat(globals.Select(global => global.Name)));
      if (initializer is not null)
        functions[initializer] = assigning;
    }

    var lowered = candidates.Where(functions.ContainsKey).SelectMany(candidate => shapes.GetValueOrDefault(candidate, []).Prepend(functions[candidate])
      .Concat(guardFunctions.TryGetValue(candidate, out var guarding) ? [guarding] : [])).ToList();
    if (initializer is null && assigning is not null)
      lowered.Add(assigning);

    // The functions that run the array callbacks (#1329).
    lowered.AddRange(lowering.Callbacks);
    // The case mapping of toLowerCase and toUpperCase and the tables it reads (#2470).
    var casing = Lowering.Casing.Closure(lowering.CaseMappings);
    lowered.AddRange(casing);

    lowered.AddRange(Classes.Define(classes, inference, lowering.Helpers));
    // The helpers of JavaScript's semantics table the variants are computed with (#1593).
    lowered.AddRange(Polypiler.Core.Frontends.JavaScript.Semantics.JsHelpers.Closure(lowering.Helpers));
    lowering.CheckNames(diagnostics);
    ModuleState.CheckInitializers(state, lowered, classes, lowering, diagnostics);
    ModuleState.CheckOrder(state, initializer is null ? null : functions.GetValueOrDefault(initializer), lowered, classes.Select(owner => owner.Ir), lowering.ModuleSites, lowering, diagnostics);
    ModuleState.CheckConstants(state, lowered, classes.Select(owner => owner.Ir), constants, lowering, diagnostics);
    if (diagnostics.Count > 0)
      return Refused(diagnostics);

    var module = new IrModule(
      Path.GetFileNameWithoutExtension(path),
      lowered,
      [.. constants.Where(constant => constant.Constant.IsPublic || lowering.Constants.Contains(constant)).Select(constant => constant.Constant), .. Lowering.Casing.Constants(casing.Select(function => function.Name).ToHashSet(StringComparer.Ordinal)),
      .. Polypiler.Core.Frontends.JavaScript.Semantics.JsHelpers.Constants(lowered.Select(function => function.Name))]) {
      Types = [.. enums.Select(named => named.Type).OfType<IrEnumType>(), .. lowering.Structs(lowered, inference.Shapes), .. classes.Select(owner => owner.Ir)],
      Globals = [.. state.Select(global => global.Global!)],
      Initializer = assigning?.Name ?? initializer?.Name,
      DynamicSemantics = lowering.Helpers.Count > 0 ? Semantics.Language : null
    };

    // A module of no function, no type and no value it hands out would be written as an empty one: refused by name instead (#4140).
    // What it does when it loads is no function of its own (#3710).
    if (module.Types.Count == 0 && module.Functions.All(function => function.Name == module.Initializer) && !module.Globals.Any(global => global.IsPublic) && !module.Constants.Any(constant => constant.IsPublic))
      diagnostics.Add(UnsupportedDescriptor.At("'a file without a function' is not supported yet", path, 1, 1));

    // An overridden method called on the object a constructor is making would run before the fields of the derived class have their values in C#'s order and after it in JavaScript's.
    foreach (var (_, call) in IrConstruction.VirtualCalls(module))
      diagnostics.Add(inference.Diagnose(lowering.Sites[call], UnsupportedDescriptor, "'a call of an overridden method on 'this' during construction' is not supported yet"));

    // A Promise.all whose order or whose rejection would show how JavaScript and .NET interleave its calls (#1330).
    diagnostics.AddRange(lowering.WhenAllProblems(module));

    if (diagnostics.Count > 0)
      return Refused(diagnostics);

    // The calls go through the guards, and the copies are named after their types, last: the checks above find their calls in the module as lowered.
    module = module with { Functions = ThroughGuards(module.Functions, guardNames.ToDictionary(entry => entry.Key, entry => entry.Value.Guard)) };
    module = Named(module, redirects.Values.Select(copy => copy.Name), guardNames);
    // The frozen Arrays the module lets out, and the writes made on the promise that a target types them read-only (#3753). A place the
    // IR has no counterpart of breaks that promise: its writes are refused here.
    var boundary = FrozenBoundary(module, inference, functions, shapes, classes, state, constants);
    if (boundary is null)
      return Refused([.. inference.BoundaryRefusals]);

    module = lowering.SettleNames(module with { FrozenBoundary = boundary });
    var caveats = new List<ImportCaveat>();
    if (!boundary.IsEmpty)
      caveats.Add(new ImportCaveat(FrozenBoundaryCaveat, IrFrozenBoundary.Describe(module)));
    if (lowering.AccessesElements)
      caveats.Add(_outOfRangeAccess);

    if (lowering.Divides)
      caveats.Add(_divisionByZero);

    if (lowering.SortsByDifference)
      caveats.Add(_sortOrder);

    if (lowering.ThrowsText)
      caveats.Add(_throwsText);

    if (lowering.TrapsNaN)
      caveats.Add(_nanStore);

    if (lowering.TrapsRange)
      caveats.Add(_statedInteger);

    if (lowering.TrapsFraction)
      caveats.Add(_statedFraction);


    if (lowering.CopiesArray)
      caveats.Add(_arrayCopy);

    if (lowering.Helpers.Contains(Polypiler.Core.Frontends.JavaScript.Semantics.JsHelpers.LocaleCompare))
      caveats.Add(_localeCompare);
    // A call at the top level of a name the file declares nowhere is the host's: named, as it does not run (#3710).
    if (collector.HostCalls.Count > 0)
      caveats.Add(new ImportCaveat(HostCall,
        "a call at the top level of a name the file declares nowhere is left to the host and does not run in the translation: "
        + string.Join(", ", collector.HostCalls.Select(call => $"{Shown(source[call.Start..call.End])} at {Where(call.Location.Start.Line, entryLine)}"))));

    // An int32 copy the module has not, as nothing lowers it or it lowers to no less, has no types to tell (#3410).
    var ordered = models.Where(model => !model.Candidate.IsNested && (!guardedCopies.ContainsKey(model.Candidate) || functions.ContainsKey(model.Candidate))).OrderBy(model => model.Candidate.Anchor.Start).ToList();
    var integers = Signatures(ordered, parameter => parameter.IsIntegerByUse && parameter.Parameter!.Type.IsWord);
    if (integers.Length > 0)
      caveats.Add(new ImportCaveat(
        IntegerParameter,
        "a parameter without a JSDoc type that its function reads only under ToInt32 or ToUint32 is that 32-bit integer; JavaScript "
        + $"coerces whatever number is passed, the imported function takes the integer: {integers}"));

    var arrays = Signatures(ordered.Where(model => model.IsPublic), parameter => parameter.IsArrayByCall);
    if (arrays.Length > 0)
      caveats.Add(new ImportCaveat(
        ArrayParameter,
        "a parameter without a JSDoc type that is used as an array has the type of the arrays the file itself passes to it; "
        + $"JavaScript takes any array, the imported function that one: {arrays}"));

    return new(module, Dropped(path, program, collector.ExportedNames, module, candidates), caveats, ordered.SelectMany(inference.Explain).ToList());
  }

  /// <summary>
  /// A warning for each name the file exports that the translation has no member for (#3783) - an object of data, a value no type of the
  /// IR holds - at its declaration: the import goes on without it, never silently.
  /// </summary>
  private static List<Diagnostic> Dropped(string path, Program program, IReadOnlyCollection<string> exported, IrModule module, List<Candidate> candidates) {
    // An object of functions is translated as its functions.
    var owners = candidates.Where(candidate => candidate.Owner is not null && module.Functions.Any(function => function.Name == candidate.Name))
      .Select(candidate => candidate.Owner!).ToHashSet(System.StringComparer.Ordinal);
    bool Present(string name) => owners.Contains(name)
      || module.Functions.Any(function => function.IsPublic && (function.Name == name || function.Name.StartsWith(name + ".", System.StringComparison.Ordinal)))
      || module.Globals.Any(global => global.IsPublic && global.Name == name) || module.Constants.Any(constant => constant.IsPublic && constant.Name == name)
      || module.Types.Any(type => type.Name == name || type.Name.StartsWith(name + ".", System.StringComparison.Ordinal));
    var declared = program.Body.Select(statement => statement is ExportNamedDeclaration { Declaration: { } inner } ? inner : statement).OfType<VariableDeclaration>()
      .SelectMany(declaration => declaration.Declarations).Where(declarator => declarator.Id is Identifier).GroupBy(declarator => ((Identifier)declarator.Id).Name)
      .ToDictionary(group => group.Key, group => (Node)group.First());
    return [.. exported.Where(name => !Present(name)).Order(System.StringComparer.Ordinal).Select(name => declared.GetValueOrDefault(name) is { } at
      ? DroppedExportDescriptor.At($"export '{name}' is not part of the translation", path, at.Location.Start.Line, at.Location.Start.Column + 1)
      : DroppedExportDescriptor.At($"export '{name}' is not part of the translation", path, 1, 1))];
  }

  /// <summary>The id of the caveat that names the calls the module leaves to its host (#3710).</summary>
  public const string HostCall = "js-host-call";

  /// <summary>A call as the caveat shows it: on one line, cut after 60 characters.</summary>
  private static string Shown(string call) {
    var line = string.Join(" ", call.Split(['\n', '\r', '\t', ' '], System.StringSplitOptions.RemoveEmptyEntries));
    return line.Length <= 60 ? line : line[..57] + "...";
  }

  /// <summary>The line of the entry file a line of the script is, or the file it requires it stands in.</summary>
  private static string Where(int line, int entryLine)
    => entryLine == 0 ? $"line {line}" : line >= entryLine ? $"line {line - entryLine + 1}" : "a file it requires";

  /// <summary>The functions that have parameters of a kind, each as its name and those parameters.</summary>
  private static string Signatures(IEnumerable<FunctionModel> models, System.Func<Variable, bool> matches)
    => string.Join(", ", models
      .Select(model => (model.Candidate.Name, Parameters: model.Parameters.Where(matches).Select(parameter => parameter.Name).ToList()))
      .Where(function => function.Parameters.Count > 0)
      .Select(function => $"{function.Name}({string.Join(", ", function.Parameters)})"));

  private static ImportResult Refused(IReadOnlyList<Diagnostic> diagnostics) => new(null, diagnostics, [], []);

  /// <summary>
  /// Parses the source as a script and, when that fails, as a module. When neither parses, the error
  /// of the attempt that got further is the one reported: a script stops at the first
  /// <c>export</c>, a module at the first construct only sloppy mode has.
  /// </summary>
  private static Program? Parse(string source, List<Comment> comments, out ParseErrorException? failure) {
    var parser = new Parser(new ParserOptions {
      EcmaVersion = EcmaVersion.ES2022,
      OnComment = (in Comment comment) => comments.Add(comment)
    });
    failure = null;
    try {
      return parser.ParseScript(source);
    } catch (ParseErrorException asScript) {
      comments.Clear();
      try {
        return parser.ParseModule(source);
      } catch (ParseErrorException asModule) {
        failure = asModule.Error!.Index > asScript.Error!.Index ? asModule : asScript;
        return null;
      }
    }
  }

  /// <summary>
  /// The names of the classes a file makes with <c>new C(…)</c>; <see langword="null"/> where it also makes
  /// objects of a class it computes, <c>new this.constructor()</c>, so that any class may have objects.
  /// </summary>
  private static HashSet<string>? Made(Node node) {
    var made = new HashSet<string>();
    var nodes = new Stack<Node>([node]);
    while (nodes.TryPop(out var current)) {
      if (current is NewExpression creation) {
        // A constructor function an object holds is named after its property, new OpCodes._BitStream(…) (#2521).
        var name = creation.Callee switch {
          Identifier { Name: var named } => named,
          MemberExpression { Computed: false, Property: Identifier { Name: var property } } path when FunctionCollector.Path(path) is not null => property,
          _ => null
        };
        if (name is null)
          return null;

        made.Add(name);
      }

      foreach (var child in current.ChildNodes)
        nodes.Push(child);
    }

    return made;
  }
}
