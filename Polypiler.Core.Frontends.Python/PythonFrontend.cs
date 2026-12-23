using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Lowering;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;
using Polypiler.Core.Frontends.Python.Syntax;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python;

/// <summary>A point where the imported code is known to behave differently from the Python it came from.</summary>
/// <param name="Id">The stable name of the difference, for example <c>py-number-widened</c>.</param>
/// <param name="Description">What Python does and what the imported code does instead.</param>
public sealed record PythonCaveat(string Id, string Description);

/// <summary>How a Python source is imported.</summary>
public sealed record PythonImportOptions {

  /// <summary>
  /// The minor version of Python 3 whose grammar the source is parsed with, as <c>ast.parse</c>'s
  /// <c>feature_version</c> sets it: from <see cref="PythonFrontend.MinimumVersion"/> to
  /// <see cref="PythonFrontend.LatestVersion"/> (the default). The constructs of a later version are
  /// refused, such as <c>match</c> before 10.
  /// </summary>
  public int Version { get; init; } = PythonFrontend.LatestVersion;

  /// <summary>Whether type hints are recorded as source contracts (the profile key <c>annotations</c>: <c>record</c>, or <c>ignore</c>).</summary>
  public bool RecordAnnotations { get; init; } = true;

  /// <summary>Whether <c>assert</c> statements are left out, as <c>python -O</c> leaves them out (the profile key <c>assertions</c>: <c>keep</c>, or <c>strip</c>).</summary>
  public bool StripAssertions { get; init; }

  /// <summary>
  /// Whether the protocols of the data model are resolved statically (O0063, #780): subscription,
  /// <c>len</c>, iteration, <c>in</c> and attribute access call the one method the proven type has.
  /// The frontend has no dynamic form of these operations, so without it the first one is refused with
  /// <see cref="PythonFrontend.ProtocolsOff"/>; <c>--disable-opt O0063</c> switches it off.
  /// </summary>
  public bool ResolveProtocols { get; init; } = true;

  /// <summary>
  /// How a module the source imports is found, by its name such as <c>pkg.helper</c>: its path and its
  /// text; <see langword="null"/> where there is no such module. Without a locator modules are files
  /// under the directory of the source (the profile key <c>searchPath</c>).
  /// </summary>
  public System.Func<string, (string Path, string Source)?>? Modules { get; init; }

}

/// <summary>What importing a Python source produced: a module, or the reasons there is none.</summary>
/// <param name="Module">The imported module, or <see langword="null"/> when there are diagnostics.</param>
/// <param name="Diagnostics">Why the source was refused; empty when <paramref name="Module"/> is set.</param>
/// <param name="Caveats">The known differences of the module, each at most once; empty without a module.</param>
/// <param name="Contracts">
/// The type hints as source contracts, <c>f.a: int</c> and <c>f.return: int</c>, in source order:
/// recorded, never trusted - a hint does not change what the imported code does.
/// </param>
public sealed record PythonImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<PythonCaveat> Caveats, IReadOnlyList<string> Contracts);

/// <summary>What checking a Python source found, as CPython decides it.</summary>
/// <param name="Parsed">Whether <c>ast.parse</c> accepts the source.</param>
/// <param name="Compiled">Whether <c>compile(source, path, "exec")</c> accepts it as well.</param>
/// <param name="Decided">Whether the frontend gives a verdict at all; it gives none for a source that declares an encoding it has no decoder for.</param>
/// <param name="Diagnostics">The error of a refused source as <see cref="PythonFrontend.SyntaxError"/>; empty for one that compiles.</param>
/// <param name="Tree">
/// The tree of a parsed source as one line of text, the fields and positions of
/// <c>ast.dump(tree, include_attributes=True)</c>, in the form the Python layer's oracle writes;
/// <see langword="null"/> for a source that does not parse.
/// </param>
public sealed record PythonCheckResult(bool Parsed, bool Compiled, bool Decided, IReadOnlyList<Diagnostic> Diagnostics, string? Tree);

/// <summary>
/// Imports Python 3: module-level functions with type hints and the calls between them, <c>int</c>,
/// <c>float</c> and <c>bool</c> arithmetic with Python's meaning - <c>/</c> always a correctly
/// rounded <c>float</c>, <c>//</c> and <c>%</c> rounding toward negative infinity, exact comparisons
/// of an <c>int</c> with a <c>float</c>, <c>and</c>/<c>or</c> giving an operand - and <c>if</c>,
/// <c>while</c>, <c>for</c> over <c>range</c> with their <c>else</c> clauses, <c>match</c> on literals
/// and <c>assert</c>. The source is tokenized, parsed and checked by the frontend itself, as CPython's
/// tokenizer, PEG parser, symbol table and code generator do; nothing is started, imported or run.
/// <para>
/// A value has the static type its hint states for a parameter, and of the values that reach it for
/// a local and a result. An <c>int</c> is the arbitrary-precision integer of the IR, whose every operation gives Python's exact
/// result: nothing wraps around and nothing overflows. Everything outside the subset is
/// refused with a diagnostic that names the construct.
/// </para>
/// </summary>
public static class PythonFrontend {

  /// <summary>The code for a source CPython refuses while it parses or compiles it.</summary>
  public const string SyntaxError = "PLY1800";

  /// <summary>The registered diagnostic of <see cref="SyntaxError"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SyntaxErrorDescriptor = new(SyntaxError, DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "python.syntax");

  /// <summary>The code for a parameter, local or result whose type is not known, or a hint the import does not know.</summary>
  public const string MissingType = "PLY1801";

  /// <summary>The registered diagnostic of <see cref="MissingType"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MissingTypeDescriptor = new(MissingType, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.types");

  /// <summary>The code for an expression outside the supported subset.</summary>
  public const string Unsupported = "PLY1802";

  /// <summary>The registered diagnostic of <see cref="Unsupported"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedDescriptor = new(Unsupported, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.subset");

  /// <summary>The code for a variable or result that values of types no type of the import holds both of reach.</summary>
  public const string MixedKinds = "PLY1803";

  /// <summary>The registered diagnostic of <see cref="MixedKinds"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MixedKindsDescriptor = new(MixedKinds, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.mixed-kinds");

  /// <summary>The code for an integer literal that 64 bits do not hold.</summary>
  public const string IntegerRange = "PLY1804";

  /// <summary>The registered diagnostic of <see cref="IntegerRange"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor IntegerRangeDescriptor = new(IntegerRange, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.int-bounds");

  /// <summary>The code for a statement outside the supported subset.</summary>
  public const string UnsupportedStatement = "PLY1810";

  /// <summary>The registered diagnostic of <see cref="UnsupportedStatement"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedStatementDescriptor = new(UnsupportedStatement, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.statements");

  /// <summary>The code for a local read where it is not assigned on every path, where python would raise <c>UnboundLocalError</c>.</summary>
  public const string MaybeUnbound = "PLY1811";

  /// <summary>The registered diagnostic of <see cref="MaybeUnbound"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MaybeUnboundDescriptor = new(MaybeUnbound, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.definite-assignment");

  /// <summary>The code for a <c>match</c> pattern outside the supported ones.</summary>
  public const string UnsupportedPattern = "PLY1812";

  /// <summary>The registered diagnostic of <see cref="UnsupportedPattern"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedPatternDescriptor = new(UnsupportedPattern, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.match");

  /// <summary>The code for a <c>for</c> over anything but <c>range</c>.</summary>
  public const string UnsupportedIteration = "PLY1813";

  /// <summary>The registered diagnostic of <see cref="UnsupportedIteration"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedIterationDescriptor = new(UnsupportedIteration, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.iteration");

  /// <summary>The code for a sequence operation outside the subset: a list method such as <c>sort</c>, <c>del a[i]</c>, <c>is</c> between lists.</summary>
  public const string UnsupportedSequence = "PLY1820";

  /// <summary>The registered diagnostic of <see cref="UnsupportedSequence"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedSequenceDescriptor = new(UnsupportedSequence, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.sequences");

  /// <summary>The code for a slice that is no value: slice assignment and deletion, a stored slice object, several dimensions.</summary>
  public const string UnsupportedSlice = "PLY1821";

  /// <summary>The registered diagnostic of <see cref="UnsupportedSlice"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedSliceDescriptor = new(UnsupportedSlice, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.slices");

  /// <summary>The code for a protocol operation while its static resolution, O0063, is switched off.</summary>
  public const string ProtocolsOff = "PLY1824";

  /// <summary>The registered diagnostic of <see cref="ProtocolsOff"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ProtocolsOffDescriptor = new(ProtocolsOff, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.protocols");

  /// <summary>The code for a string operation outside the subset: f-strings, formatting, <c>join</c>, <c>split</c>, <c>decode</c>.</summary>
  public const string UnsupportedString = "PLY1822";

  /// <summary>The registered diagnostic of <see cref="UnsupportedString"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedStringDescriptor = new(UnsupportedString, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.strings");

  /// <summary>The code for a <c>struct</c> format or an <c>array</c> typecode outside the portable subset.</summary>
  public const string UnsupportedLayout = "PLY1823";

  /// <summary>The registered diagnostic of <see cref="UnsupportedLayout"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedLayoutDescriptor = new(UnsupportedLayout, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.layouts");

  /// <summary>The code for a parameter default of a mutable type, one object shared across calls.</summary>
  public const string MutableDefault = "PLY1834";

  /// <summary>The registered diagnostic of <see cref="MutableDefault"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MutableDefaultDescriptor = new(MutableDefault, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.defaults");

  /// <summary>The code for a class feature outside dataclasses, simple final classes and enums: bases, <c>super()</c>, <c>@classmethod</c>, operator methods.</summary>
  public const string UnsupportedClass = "PLY1840";

  /// <summary>The registered diagnostic of <see cref="UnsupportedClass"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedClassDescriptor = new(UnsupportedClass, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.classes");

  /// <summary>The code for a generic declaration: <c>Generic[T]</c>, <c>TypeVar</c>, type parameters.</summary>
  public const string UnsupportedGeneric = "PLY1841";

  /// <summary>The registered diagnostic of <see cref="UnsupportedGeneric"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedGenericDescriptor = new(UnsupportedGeneric, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.generics");

  /// <summary>The code for a <c>dict</c> or <c>set</c> operation.</summary>
  public const string UnsupportedDict = "PLY1842";

  /// <summary>The registered diagnostic of <see cref="UnsupportedDict"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedDictDescriptor = new(UnsupportedDict, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.dicts");

  /// <summary>The code for an exception construct outside the subset: <c>raise … from</c>, <c>with</c>, exception groups, exception classes with members.</summary>
  public const string UnsupportedException = "PLY1843";

  /// <summary>The registered diagnostic of <see cref="UnsupportedException"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedExceptionDescriptor = new(UnsupportedException, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.exceptions");

  /// <summary>The code for an attribute created outside <c>__init__</c>, and for <c>setattr</c>, <c>getattr</c> and their kin.</summary>
  public const string DynamicAttribute = "PLY1844";

  /// <summary>The registered diagnostic of <see cref="DynamicAttribute"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor DynamicAttributeDescriptor = new(DynamicAttribute, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.attributes");

  /// <summary>The code for a feature of functions outside the subset: defaults, keyword arguments, decorators, nested functions.</summary>
  public const string UnsupportedFunction = "PLY1830";

  /// <summary>The registered diagnostic of <see cref="UnsupportedFunction"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedFunctionDescriptor = new(UnsupportedFunction, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.functions");

  /// <summary>The code for a function value that escapes, a lambda, a generator or a coroutine.</summary>
  public const string EscapingFunction = "PLY1832";

  /// <summary>The registered diagnostic of <see cref="EscapingFunction"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor EscapingFunctionDescriptor = new(EscapingFunction, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.function-values");

  /// <summary>The code for a name that is neither part of the import nor a supported built-in, and for an import.</summary>
  public const string Unresolved = "PLY1833";

  /// <summary>The registered diagnostic of <see cref="Unresolved"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnresolvedDescriptor = new(Unresolved, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "python.names");

  /// <summary>The caveat of a module that stores a narrower number where a wider one is held.</summary>
  public const string Widened = "py-number-widened";

  /// <summary>The caveat of a module that raises an <c>int</c> to an <c>int</c> power whose sign is not known.</summary>
  public const string PowerSign = "py-int-power-sign";

  /// <summary>The caveat of a module that raises a <c>float</c> to a power.</summary>
  public const string ComplexPower = "py-complex-power";

  /// <summary>The caveat of a module that compares floats inside lists and tuples, or searches for one.</summary>
  public const string FloatIdentity = "py-float-identity";

  /// <summary>The caveat of a module that sorts floats.</summary>
  public const string SortNaN = "py-sort-nan";

  /// <summary>The caveat of a module that makes characters with <c>chr</c>.</summary>
  public const string Surrogates = "py-str-surrogates";

  /// <summary>The caveat of a module that keeps an <c>int</c> where the IR holds one in 64 bits: a field, a tuple, an optional, a table, an index.</summary>
  public const string HeldInt = "py-int-held-64";

  /// <summary>The caveat of a module whose module-level <c>try</c> ran an <c>except ImportError</c> handler for a module outside the import (#1753), or one of whose functions imports such a module (#1859).</summary>
  public const string ImportFallback = "py-import-fallback";

  private static readonly Dictionary<string, string> _caveats = new() {
    [Widened] = "a bool or int passed or stored where a type hint or a container holds a wider number is converted to the wider type "
      + "when it is stored; Python keeps the narrower value, which compares equal but has its own type",
    [PowerSign] = "an int raised to an int power whose sign the import does not know is an int, and a negative power raises ValueError, "
      + "where Python gives a float",
    [ComplexPower] = "a negative float raised to a fractional power raises ArithmeticError, where Python gives a complex number",
    [FloatIdentity] = "a NaN inside a list or tuple, or searched for with in, is unequal to itself; CPython finds the very same NaN object equal to itself",
    [SortNaN] = "floats sorted with a NaN among them are ordered by a stable merge sort; CPython's timsort may order them otherwise",
    [Surrogates] = "a str is held as UTF-16: a lone high surrogate followed by a lone low surrogate made with chr is one code point, where Python has two",
    [ImportFallback] = "a module-level try ran its except ImportError handler, or an import inside a function raises ModuleNotFoundError, because a module it imports is outside the import; "
      + "CPython runs the body of the try, or the rest of the function, where that module exists, such as a C accelerator",
    [HeldInt] = "an int kept in an attribute, a tuple, an optional, a module table or variable, a key of a dict or an element of a set, or used as an index, a count or an argument of the "
      + "byte and struct operations, is a 64-bit integer there: one outside -2**63 .. 2**63 - 1 raises OverflowError, where Python keeps it exact"
  };

  /// <summary>The oldest minor version of Python 3 the frontend parses for.</summary>
  public const int MinimumVersion = 8;

  /// <summary>The newest minor version of Python 3 the frontend parses for, the default.</summary>
  public const int LatestVersion = 14;

  /// <summary>
  /// Python's semantics table (ADR 0300 decision 4): the kinds a dynamic operation gives, the errors it
  /// raises and the typed IR of the pairs that have one, which the shared de-dynamicization reads for a
  /// module whose <see cref="IrModule.DynamicSemantics"/> names it; its helpers are those of
  /// <see cref="Semantics.PyHelpers"/>.
  /// </summary>
  public static Polypiler.Core.Analysis.Dynamic.IDynamicSemantics Semantics => Python.Semantics.PySemantics.Instance;

  /// <summary>Imports one Python source file.</summary>
  /// <param name="path">The name of the file, used in diagnostics; its stem names the module.</param>
  /// <param name="source">The text of the file.</param>
  /// <param name="options">How to import; <see langword="null"/> for the defaults.</param>
  /// <returns>The module, or the diagnostics that explain why there is none.</returns>
  public static PythonImportResult Import(string path, string source, PythonImportOptions? options = null) {
    options ??= new();
    var parsed = PythonSyntax.Parse(source, Version(options));
    if (parsed.Error is { } error)
      return new(null, [Refusal(path, error)], [], []);

    var previous = (Tuples.Current, Classes.Current);
    Tuples.Current = new();
    Classes.Current = new();
    try {
      return Run(path, source, parsed.Module!, options);
    } finally {
      (Tuples.Current, Classes.Current) = previous;
    }
  }

  /// <summary>Checks a source given as text, as <c>ast.parse(str)</c> and <c>compile(str, path, "exec")</c> do.</summary>
  /// <param name="path">The name of the file, used in diagnostics.</param>
  /// <param name="source">The text; an encoding declaration in it is ignored, as CPython ignores it in a str.</param>
  /// <param name="options">The version to parse for; <see langword="null"/> for the defaults.</param>
  /// <returns>The verdicts, the error and the tree.</returns>
  public static PythonCheckResult Check(string path, string source, PythonImportOptions? options = null)
    => Checked(path, PythonSyntax.Parse(source, Version(options ?? new())));

  /// <summary>Checks a source given as bytes, as <c>ast.parse(bytes)</c> and <c>compile(bytes, path, "exec")</c> do: its BOM and encoding declaration count.</summary>
  /// <param name="path">The name of the file, used in diagnostics.</param>
  /// <param name="source">The bytes of the file.</param>
  /// <param name="options">The version to parse for; <see langword="null"/> for the defaults.</param>
  /// <returns>The verdicts, the error and the tree.</returns>
  public static PythonCheckResult Check(string path, byte[] source, PythonImportOptions? options = null)
    => Checked(path, PythonSyntax.Parse(source, Version(options ?? new())));

  private static PythonCheckResult Checked(string path, PySyntaxResult result)
    => new(result.Parsed, result.Parsed && result.Error is null, !result.Undecided, result.Error is { } error ? [Refusal(path, error)] : [],
      result.Module is { } module && result.Parsed ? PyDump.Canonical(module) : null);

  private static int Version(PythonImportOptions options)
    => options.Version is >= MinimumVersion and <= LatestVersion
      ? options.Version
      : throw new System.ArgumentOutOfRangeException(nameof(options), options.Version, $"the Python frontend parses for 3.{MinimumVersion} to 3.{LatestVersion}");

  /// <summary>CPython's error as <see cref="SyntaxError"/>: its class and its message.</summary>
  private static Diagnostic Refusal(string path, PyError error)
    => SyntaxErrorDescriptor.At($"{error.Type}: {error.Text}", path, System.Math.Max(1, error.Line), System.Math.Max(1, error.Column));

  private static PythonImportResult Run(string path, string source, PyNode tree, PythonImportOptions options, NamedTupleShapes? shapes = null) {
    shapes ??= new();
    var diagnostics = new List<Diagnostic>();
    var bound = new Dictionary<PyNode, Variable>(ReferenceEqualityComparer.Instance);
    var name = Path.GetFileNameWithoutExtension(path);
    var locate = Locator(path, options, diagnostics);
    var collector = new Collector(locate, bound, diagnostics, shapes, Version(options));
    var main = collector.Collect(new ModuleSource(name, new SourceFile(path, source), tree), true);
    var modules = collector.Modules;
    // A namedtuple of the import (#2081): a first pass types its fields as the calls give them, the second declares it with those types.
    if (shapes.Found && !shapes.Probing && !shapes.Probed) {
      shapes.Probing = true;
      _ = Run(path, source, tree, options, shapes);
      (shapes.Probing, shapes.Probed) = (false, true);
      return Run(path, source, tree, options, shapes);
    }

    ModuleDeletions.Check(modules, diagnostics);
    if (main.Functions.Count == 0 && main.Classes.Count == 0 && diagnostics.Count == 0)
      diagnostics.Add(main.File.At(main.Node, UnsupportedStatementDescriptor, "statement 'a module without a function' is not supported by the Python frontend"));

    foreach (var module in modules) {
      ScopeResolver.ModuleScopes(module, bound);
      var check = new SubsetCheck(module, bound, diagnostics);
      check.CheckModule();
      foreach (var function in module.Functions.Values.Concat(module.Classes.Values.SelectMany(type => type.Methods.Values)))
        check.Check(function);
    }

    var notes = new LoweringNotes();
    var helpers = new PythonHelpers(modules.SelectMany(module => module.AllFunctions.Select(function => function.Name).Concat(module.Classes.Keys)).ToHashSet());
    var context = new LoweringContext(bound, helpers, notes, options) {
      Decodes = modules.Any(module => module.Decodes),
      ExitsBySystemExit = PySystemExit.Used(modules),
      ClassModules = modules.SelectMany(module => module.Classes.Values.Select(type => (Type: type, Module: module.Name))).ToDictionary(pair => pair.Type, pair => pair.Module)
    };
    if (diagnostics.Count == 0) {
      foreach (var module in modules) {
        Names(module);
        ClassDeclarations.Signatures(module);
        ClassDeclarations.Enums(module, context);
      }

      var evaluation = new ModuleEvaluation(context, new TypeInference(modules, bound, diagnostics), diagnostics);
      foreach (var module in modules)
        evaluation.Run(module);
    }

    if (diagnostics.Count == 0)
      foreach (var module in modules)
        foreach (var function in module.AllFunctions)
          new DefiniteAssignment(module.File, function, bound, diagnostics).Run();

    var inferred = diagnostics.Count == 0;
    if (inferred)
      new TypeInference(modules, bound, diagnostics).Run();

    // The first pass of a namedtuple ends with its types, where the import got as far as typing them; else the second reports what stopped it.
    if (shapes.Probing) {
      if (inferred)
        shapes.Harvest(modules);

      return new(null, [.. diagnostics], [], []);
    }

    var lowered = new List<IrFunction>();
    var globals = new List<IrGlobal>();
    if (diagnostics.Count == 0) {
      foreach (var module in modules) {
        ClassDeclarations.Records(module, context, diagnostics);
        foreach (var global in module.GlobalVariables.Values) {
          // A function value the initializer gives (#2066) starts as no function, which nothing reads before it runs.
          if (global.Deferred) {
            global.Ir = new IrGlobal(Unique(module, global.Name, globals), PyTypes.Held(global.Type), null);
            globals.Add(global.Ir);
            continue;
          }

          var initial = global.Initial!;
          // A variable of the module holds an int as a field does (PyTypes.Held); a bool or an int a float variable starts with is that float.
          var value = initial.Type == global.Type ? initial.Value!
            : global.Type.Kind == PyKind.Variant ? Variant(initial)
            : initial.Type.Kind == PyKind.None ? FunctionLowering.NoneOf(global.Type)
            : initial.Value is IrBigConst integer ? Ir.Float((double)integer.Value) : Ir.Float(((IrConst)initial.Value!).Value);
          global.Ir = new IrGlobal(Unique(module, global.Name, globals), PyTypes.Held(global.Type), Ir.Fit(value, PyTypes.Held(global.Type)));
          globals.Add(global.Ir);
        }

        // A default or a module-level name whose value calls code of the module is a variable of its own, which the
        // initializer gives its value (#2018, #2028). It starts as the zero of its type, which nothing reads before the initializer runs.
        var lowering = new FunctionLowering(context, module, null);
        foreach (var deferred in module.Deferred) {
          if (deferred.Name is { } known && module.Constants[known].Table is { } assigned) {
            deferred.Held = assigned;
            continue;
          }

          if (deferred.Name is { } rebound && module.GlobalVariables.TryGetValue(rebound, out var variable) && variable.Deferred) {
            deferred.Held = variable.Ir;
            continue;
          }

          var held = Held(module, deferred, lowering, globals, diagnostics);
          if (held is null)
            continue;

          deferred.Held = held;
          if (deferred.Parameter is { } parameter)
            parameter.DefaultValue = new ConstantValue(parameter.Type, null, held);
          else
            module.Constants[deferred.Name!] = new ConstantValue(module.DeferredNames[deferred.Name!], null, held);

          globals.Add(held);
        }
      }
    }

    if (diagnostics.Count == 0) {
      foreach (var module in modules) {
        ClassDeclarations.Members(module, context, new FunctionLowering(context, module, null));
        foreach (var function in module.Functions.Values.Concat(module.Classes.Values.Where(type => type.Ir is not null).SelectMany(type => type.Methods.Values))) {
          try {
            lowered.Add(new FunctionLowering(context, module, function).Lower());
          } catch (Refusal refusal) {
            diagnostics.Add(refusal.Diagnostic);
          }
        }
      }
    }

    var initializer = diagnostics.Count == 0 ? Defaults(modules, context, globals, lowered, diagnostics) : null;
    if (diagnostics.Count > 0)
      return new(null, [.. diagnostics.OrderBy(diagnostic => diagnostic.File == path ? 0 : 1).ThenBy(diagnostic => diagnostic.Line).ThenBy(diagnostic => diagnostic.Column)], [], []);

    var caveats = new List<string>();
    if (collector.Fallbacks.Count > 0)
      caveats.Add(ImportFallback);

    if (notes.Widens)
      caveats.Add(Widened);

    if (notes.PowersBySignUnknown)
      caveats.Add(PowerSign);

    if (notes.PowersFloats)
      caveats.Add(ComplexPower);

    if (notes.SearchesFloats)
      caveats.Add(FloatIdentity);

    if (notes.SortsFloats)
      caveats.Add(SortNaN);

    if (notes.Characters)
      caveats.Add(Surrogates);

    IrFunction[] own = [.. lowered, .. context.Made, .. helpers.Functions, .. Tuples.Current.Constructors];
    // A value of several types is computed by the helpers of the semantics table: those it calls and theirs, once each (#1594).
    var made = own.Select(function => function.Name).ToHashSet();
    var variants = Python.Semantics.PyHelpers.Closure(own.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCall>().Select(call => call.Function)
        .Where(called => called.StartsWith(Python.Semantics.PyHelpers.Prefix, System.StringComparison.Ordinal)).Distinct())
      .Where(function => !made.Contains(function.Name)).ToList();
    var dynamic = variants.Count > 0 || own.Any(function => function.ReturnType.IsVariant || function.Parameters.Concat(function.Locals).Any(local => local.Type.IsVariant));
    IrFunction[] functions = [.. own, .. variants];
    if (functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node is IrConvert { Contract: IrConversion.Trap, Operand.Type.IsBigInt: true }))
      caveats.Add(HeldInt);

    var imported = new IrModule(name, functions, Python.Semantics.PyHelpers.Constants(variants)) {
      Caveats = caveats,
      Types = [.. Tuples.Current.Structs, .. Tuples.Current.Classes, .. context.Types, .. Python.Semantics.PyHelpers.Types(variants)],
      Globals = [.. context.Tables, .. globals],
      DynamicSemantics = dynamic ? Semantics.Language : null,
      Initializer = initializer
    };
    if (initializer is not null && Raises(imported, modules) is { } raised)
      return new(null, [raised], [], []);

    var contracts = options.RecordAnnotations ? Contracts(modules, notes) : [];
    return new(imported, [], [.. caveats.Select(id => new PythonCaveat(id, id == ImportFallback ? $"{_caveats[id]} (here: {string.Join(", ", collector.Fallbacks)})" : _caveats[id]))], contracts);
  }

  /// <summary>
  /// The initializer that gives every default calling code of the module its value, in the order the
  /// modules and their defs run (#2018), or <see langword="null"/> where there is none. A default whose
  /// code reads or writes a variable of the module is refused: the initializer runs after every variable
  /// has its first value, not where the def stands.
  /// </summary>
  private static string? Defaults(List<ModuleModel> modules, LoweringContext context, List<IrGlobal> globals, List<IrFunction> lowered, List<Diagnostic> diagnostics) {
    var deferred = modules.SelectMany(module => module.Deferred.Select(value => (module, value))).ToList();
    if (deferred.Count == 0)
      return null;

    var variables = modules.SelectMany(module => module.GlobalVariables.Values).Select(global => global.Ir!).ToHashSet();
    var statements = new List<IrStmt>();
    var locals = new List<IrLocal>();
    for (var index = 0; index < deferred.Count; ++index) {
      var (module, value) = deferred[index];
      // The code a value calls may read what the initializer has given its value before, nothing it gives one later (#2028).
      var later = deferred.Skip(index + 1).Select(entry => entry.value.Held!).Except(deferred.Take(index + 1).Select(entry => entry.value.Held!));
      var touching = Touching([.. lowered, .. context.Made], [.. variables, .. later]);
      // CPython runs the value where the statement stands: a function or a class defined after it is not there yet.
      var undefined = Reaching([.. lowered, .. context.Made], Later(module, value.Position, lowered));
      try {
        var (prefix, computed, used) = new FunctionLowering(context, module, null).ModuleDefault(value.Expression, value.Parameter?.Type ?? module.DeferredNames[value.Name!]);
        var called = Called(prefix.SelectMany(IrTree.Nodes).Concat(IrTree.Nodes(computed))).ToList();
        if (called.FirstOrDefault(undefined.Contains) is not null)
          throw module.File.Refuse(value.Statement, UnsupportedStatementDescriptor,
            $"statement '{value.Described}, which calls code the module defines only after it, which raises NameError,' is not supported by the Python frontend");

        if (called.Any(touching.Contains))
          throw module.File.Refuse(value.Statement, UnsupportedStatementDescriptor,
            $"statement '{value.Described}, which calls code that reads or writes a variable of the module,' is not supported by the Python frontend");

        locals.AddRange(used);
        if (value.Guard is { } guard) {
          // A statement of a branch of a module-level if runs where the branch taken is its own (#2039).
          var at = value.Statement.Range;
          var tests = new List<PyNode>();
          for (var branch = guard; branch is not null; branch = branch.Outer)
            tests.Insert(0, PyAst.Make("Compare", at, PyAst.Make("Name", at, branch.Index, PyAst.Singleton("Load")), new List<PyNode> { PyAst.Singleton("Eq") },
              new List<PyNode> { PyAst.Make("Constant", at, new System.Numerics.BigInteger(branch.Branch), null) }));

          var test = tests.Count == 1 ? tests[0] : PyAst.Make("BoolOp", at, PyAst.Singleton("And"), tests);
          var (before, taken, held) = new FunctionLowering(context, module, null).ModuleDefault(test, PyType.Bool);
          locals.AddRange(held);
          statements.AddRange(before);
          statements.Add(new IrIf(taken, new IrBlock([.. prefix, new IrGlobalAssign(value.Held!, computed)]), null));
        } else {
          statements.AddRange(prefix);
          statements.Add(new IrGlobalAssign(value.Held!, computed));
        }

        value.End = statements.Count;
      } catch (Refusal refusal) {
        diagnostics.Add(refusal.Diagnostic);
      }
    }

    var name = "__defaults";
    while (lowered.Any(function => function.Name == name) || globals.Any(global => global.Name == name))
      name += "_";

    lowered.Add(new IrFunction(name, false, IrType.Void, [], locals, new IrBlock([.. statements, new IrReturn(null)])));
    return name;
  }

  /// <summary>
  /// The refusal of the first default that raises where the module is loaded, as a module-level
  /// statement that raises is refused (#2018), or <see langword="null"/>: the interpreter runs the
  /// initializer.
  /// </summary>
  private static Diagnostic? Raises(IrModule imported, List<ModuleModel> modules) {
    try {
      Instantiate(imported);
      return null;
    } catch (IrException exception) {
      var (module, value) = modules.SelectMany(module => module.Deferred.Select(value => (module, value))).First(entry => Raises(imported, entry.value.End));
      return module.File.At(value.Statement, UnsupportedStatementDescriptor,
        $"statement '{value.Described}, which raises {Classes.PythonName(exception.Class)} when the module is imported,' is not supported by the Python frontend");
    }
  }

  /// <summary>
  /// Runs the initializer of a module on every platform the IR's host knows: a module-level <c>if</c>
  /// may test the platform (#2039), so what it raises on one platform is raised where the module is
  /// imported there. The host has no arguments, no environment and no files.
  /// </summary>
  private static void Instantiate(IrModule imported) {
    foreach (var platform in IrHostOperations.Platforms)
      IrInterpreter.InstantiateHosted(imported, new FixedHost([], new Dictionary<string, string>(), platform));
  }

  /// <summary>Whether the initializer raises before its first statements, up to a value's, have run.</summary>
  private static bool Raises(IrModule imported, int until) {
    var start = imported.Functions.First(function => function.Name == imported.Initializer);
    var statements = start.Body.Statements;
    var probe = imported with { Functions = [.. imported.Functions.Select(function => function == start ? function with { Body = new IrBlock([.. statements.Take(until), new IrReturn(null)]) } : function)] };
    try {
      Instantiate(probe);
      return false;
    } catch (IrException) {
      return true;
    }
  }

  /// <summary>
  /// The variable of the module a deferred value goes to, which starts as the zero of its type: the IR's
  /// own zero of an int, which an initializer of a global holds no arbitrary-precision constant for.
  /// <see langword="null"/> where a variable cannot hold the value: a tuple.
  /// </summary>
  private static IrGlobal? Held(ModuleModel module, DeferredValue deferred, FunctionLowering lowering, List<IrGlobal> globals, List<Diagnostic> diagnostics) {
    var pyType = deferred.Parameter?.Type ?? module.DeferredNames[deferred.Name!];
    var type = PyTypes.Ir(pyType);
    if (type.IsStruct || type.Element is { IsStruct: true }) {
      diagnostics.Add(module.File.At(deferred.Expression, UnsupportedStatementDescriptor,
        $"statement '{deferred.Described} of the type {pyType}, which calls code of the module,' is not supported by the Python frontend: a variable of the module holds no tuple"));
      return null;
    }

    var name = deferred.Parameter is { } of ? $"_{of.Name}_default" : deferred.Name!;
    return new IrGlobal(Unique(module, name, globals), type, lowering.Nothing(pyType) is { } zero and not IrBigConst ? zero : null);
  }

  /// <summary>The functions that read or write one of the variables, themselves or through a function they call.</summary>
  private static HashSet<string> Touching(List<IrFunction> functions, HashSet<IrGlobal> variables) {
    static IEnumerable<IrStmt> Statements(IrStmt statement)
      => [statement, .. (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements)).SelectMany(Statements)];
    return Reaching(functions, [.. functions.Where(function => IrTree.Nodes(function.Body).OfType<IrGlobalRef>().Any(read => variables.Contains(read.Global))
      || Statements(function.Body).OfType<IrGlobalAssign>().Any(write => variables.Contains(write.Global))).Select(function => function.Name)]);
  }

  /// <summary>The functions given, and those that call one of them, directly or through a function they call.</summary>
  private static HashSet<string> Reaching(List<IrFunction> functions, HashSet<string> reached) {
    var calls = functions.ToDictionary(function => function.Name, function => Called(IrTree.Nodes(function.Body)).ToHashSet());
    for (var changed = true; changed;) {
      changed = false;
      foreach (var (function, called) in calls)
        if (!reached.Contains(function) && called.Overlaps(reached))
          changed = reached.Add(function);
    }

    return reached;
  }

  /// <summary>The functions nodes call: by name, as a constructor, as a method or as a function value.</summary>
  private static IEnumerable<string> Called(IEnumerable<IrExpr> nodes) => nodes.Select(node => node switch {
    IrCall call => call.Function,
    IrNew made => made.Constructor.Function,
    IrMethodCall method => method.Method.Function,
    IrFunctionRef reference => reference.Function,
    _ => null
  }).OfType<string>();

  /// <summary>The functions of the IR of the functions and the classes a module defines after one of its statements (#2028).</summary>
  private static HashSet<string> Later(ModuleModel module, int position, List<IrFunction> lowered) {
    var later = module.Statements.Skip(position + 1).ToList();
    var functions = later.Where(statement => statement.Is("FunctionDef")).Select(statement => module.Functions[statement.Text("name")!].IrName);
    var classes = later.Where(statement => statement.Is("ClassDef")).Select(statement => module.Prefix + statement.Text("name") + ".").ToList();
    return [.. functions, .. lowered.Select(function => function.Name).Where(name => classes.Any(type => name.StartsWith(type, System.StringComparison.Ordinal)))];
  }

  /// <summary>The names the functions of a module have in the IR: their own in the module the import started from, the module's before them in another.</summary>
  private static void Names(ModuleModel module) {
    var prefix = module.Prefix;
    foreach (var function in module.Functions.Values)
      function.IrName = prefix + function.Name;
  }

  private static string Unique(ModuleModel module, string name, List<IrGlobal> globals) {
    var candidate = (module.IsMain ? "" : module.Name.Replace('.', '_') + "_") + name;
    while (globals.Any(global => global.Name == candidate) || module.Functions.ContainsKey(candidate))
      candidate += "_";

    return candidate;
  }

  /// <summary>
  /// How the modules a source imports are found: by the options' locator, or as files under the
  /// directory of the source - <c>a/b.py</c> for <c>a.b</c>, or <c>a/b/__init__.py</c> for a package -
  /// parsed the same way, never imported or run.
  /// </summary>
  private static System.Func<string, ModuleSource?> Locator(string path, PythonImportOptions options, List<Diagnostic> diagnostics) {
    var cache = new Dictionary<string, ModuleSource?>();
    return name => {
      if (cache.TryGetValue(name, out var known))
        return known;

      ModuleSource? found = null;
      if (options.Modules?.Invoke(name) is { } given) {
        found = Parse(name, given.Path, given.Source, given.Path.EndsWith("__init__.py", System.StringComparison.Ordinal), options, diagnostics);
      } else if (options.Modules is null) {
        var root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var relative = Path.Combine([root, .. name.Split('.')]);
        foreach (var (file, package) in new[] { (relative + ".py", false), (Path.Combine(relative, "__init__.py"), true) }) {
          if (!File.Exists(file))
            continue;

          found = Parse(name, file, File.ReadAllText(file), package, options, diagnostics);
          break;
        }
      }

      cache[name] = found;
      return found;
    };
  }

  private static ModuleSource? Parse(string name, string path, string source, bool package, PythonImportOptions options, List<Diagnostic> diagnostics) {
    var parsed = PythonSyntax.Parse(source, Version(options));
    if (parsed.Error is { } error) {
      diagnostics.Add(Refusal(path, error));
      return null;
    }

    return new ModuleSource(name, new SourceFile(path, source), parsed.Module!, package);
  }

  /// <summary>
  /// The first value of a module variable that holds values of several types (#1985): the constant
  /// tagged with its type, an <c>int</c> as the arbitrary-precision integer, <c>None</c> as the empty variant.
  /// </summary>
  private static IrExpr Variant(ConstantValue initial) => initial.Type.Kind switch {
    PyKind.None => new IrVariantOf(IrVariantTag.Null, null),
    PyKind.Bool => new IrVariantOf(IrVariantTag.Bool, initial.Value!),
    PyKind.Int => new IrVariantOf(IrVariantTag.BigInt, Ir.Fit(initial.Value!, IrType.BigInt)),
    PyKind.Float => new IrVariantOf(IrVariantTag.F64, initial.Value!),
    _ => new IrVariantOf(IrVariantTag.String, initial.Value!)
  };

  /// <summary>The description of a caveat, by its name.</summary>
  /// <param name="id">The name of the caveat, such as <see cref="Widened"/>.</param>
  /// <returns>What Python does and what the imported code does instead.</returns>
  public static string Describe(string id) => _caveats[id];

  /// <summary>The contracts the hints of parameters, results and locals state, function by function.</summary>
  private static List<string> Contracts(IEnumerable<ModuleModel> modules, LoweringNotes notes) {
    var contracts = new List<string>();
    foreach (var module in modules)
      foreach (var function in module.AllFunctions) {
        foreach (var parameter in function.Parameters.Where(parameter => parameter.Hint is not null))
          contracts.Add($"{function.Qualified}.{parameter.Name}: {module.File.Quote(parameter.Hint!)}");

        if (function.ReturnHint is { } returns)
          contracts.Add($"{function.Qualified}.return: {module.File.Quote(returns)}");

        contracts.AddRange(notes.Contracts.Where(contract => contract.StartsWith(function.Qualified + ".", System.StringComparison.Ordinal)));
      }

    return contracts;
  }

}
