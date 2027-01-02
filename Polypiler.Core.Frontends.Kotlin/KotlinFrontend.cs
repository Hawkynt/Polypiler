using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Lowering;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin;

/// <summary>What an import of a Kotlin file gives: the module, or the diagnostics of why there is none.</summary>
/// <param name="Module">The module, or <see langword="null"/> when the source is refused.</param>
/// <param name="Diagnostics">The diagnostics, in source order.</param>
public sealed record KotlinImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>A Kotlin file to import: its name, which the diagnostics name, and its text.</summary>
/// <param name="FileName">The name.</param>
/// <param name="Text">The text.</param>
public sealed record KotlinSource(string FileName, string Text) {

  /// <summary>The name.</summary>
  public string FileName { get; } = FileName ?? throw new ArgumentNullException(nameof(FileName));

  /// <summary>The text.</summary>
  public string Text { get; } = Text ?? throw new ArgumentNullException(nameof(Text));

}

/// <summary>
/// The Kotlin frontend (#414): imports a Kotlin file for the JVM into the IR. The parser is this
/// repository's recursive-descent parser after the grammar of the Kotlin language specification, so
/// that an import needs no JVM; <c>kotlinc</c> is the oracle the tests compare with. The subset is
/// that of the first verified families: the numbers with Kotlin's semantics (<c>Int</c> and
/// <c>Long</c> wrap, <c>/</c> truncates and throws on a zero divisor, the smallest value divided by
/// -1 wraps, shifts mask the count), the unsigned types, conversions, <c>if</c>, <c>when</c>,
/// <c>while</c>, <c>do</c>-<c>while</c>, <c>for</c> over ranges, progressions, arrays and strings,
/// labelled jumps, top-level functions, constants and properties, primitive arrays and strings,
/// objects and companions, final classes with their properties, constructors and methods, and the
/// <c>kotlin.math</c> functions. A
/// construct outside it is refused with a code of its family: <c>PLY1600</c> a syntax error,
/// <c>PLY1601</c> a number or operator, <c>PLY1610</c> control flow, <c>PLY1620</c> arrays and
/// strings, <c>PLY1630</c> functions and names, <c>PLY1640</c> declared types.
/// </summary>
public static class KotlinFrontend {

  /// <summary>The code of a syntax error.</summary>
  public const string SyntaxErrorCode = "PLY1600";

  /// <summary>The code of a number, an operator or a conversion outside the subset.</summary>
  public const string ScalarCode = "PLY1601";

  /// <summary>The code of a control construct outside the subset.</summary>
  public const string ControlCode = "PLY1610";

  /// <summary>The code of an array or string construct outside the subset.</summary>
  public const string MemoryCode = "PLY1620";

  /// <summary>The code of a function, a call or a name outside the subset or unresolved.</summary>
  public const string FunctionCode = "PLY1630";

  /// <summary>The code of a declared type outside the subset: a class, an interface, an object, a nullable type.</summary>
  public const string TypeCode = "PLY1640";

  /// <summary>The code of the warning that a guarantee of the source is dropped: the lock of <c>@Synchronized</c>.</summary>
  public const string DroppedGuaranteeCode = "PLY1641";

  /// <summary>The code of a note: the translated program reads resources from its directory, which must ship there (#4285).</summary>
  public const string ShippedResourceCode = "PLY1642";

  /// <summary>
  /// The caveat of a module that reads the order of a <c>HashMap</c> or a <c>HashSet</c> whose keys the
  /// JVM hashes by their identity (#2777): an enum entry, an instance of a class that does not override
  /// <c>hashCode</c>. Their order differs from run to run of the JVM; the imported code keeps the order of
  /// insertion, which is one of the orders the JVM allows, not one a run of it reproduces.
  /// </summary>
  public const string IdentityHashOrder = "kt-identity-hash-order";

  /// <summary>What <see cref="IdentityHashOrder"/> says.</summary>
  public const string IdentityHashOrderDescription =
    "the iteration order of a HashMap or a HashSet whose keys are enum entries or objects of a class without hashCode follows "
    + "their identity hashes, which differ from run to run of the JVM; the imported code iterates in the order of insertion, "
    + "an order the JVM allows, not a reproducible one";

  /// <summary>The registered diagnostic of <see cref="SyntaxErrorCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SyntaxError = new(SyntaxErrorCode, DiagnosticSeverity.Error, ExitCode.InvalidSource, "Kotlin syntax error: {0}", "kotlin.frontend.syntax");

  /// <summary>The registered diagnostic of <see cref="ScalarCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Scalar = new(ScalarCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "kotlin.frontend.scalar");

  /// <summary>The registered diagnostic of <see cref="ControlCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Control = new(ControlCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "kotlin.frontend.control");

  /// <summary>The registered diagnostic of <see cref="MemoryCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Memory = new(MemoryCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "kotlin.frontend.memory");

  /// <summary>The registered diagnostic of <see cref="FunctionCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Function = new(FunctionCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "kotlin.frontend.function");

  /// <summary>The registered diagnostic of <see cref="TypeCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Type = new(TypeCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "kotlin.frontend.type");

  /// <summary>The registered diagnostic of <see cref="DroppedGuaranteeCode"/>: a warning, the import goes on.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor DroppedGuarantee = new(DroppedGuaranteeCode, DiagnosticSeverity.Warning, null, "{0}", "kotlin.frontend.dropped");

  /// <summary>The registered diagnostic of <see cref="ShippedResourceCode"/>: information, the import goes on.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ShippedResource = new(ShippedResourceCode, DiagnosticSeverity.Info, null, "{0}", "kotlin.frontend.resource");

  /// <summary>Imports a Kotlin file.</summary>
  /// <param name="fileName">The file's name, which names the module.</param>
  /// <param name="source">Its text.</param>
  /// <returns>The module with the warnings of its import, or the diagnostics of why there is none.</returns>
  public static KotlinImportResult Import(string fileName, string source) {
    ArgumentNullException.ThrowIfNull(fileName);
    ArgumentNullException.ThrowIfNull(source);
    return Import([new KotlinSource(fileName, source)]);
  }

  /// <summary>
  /// Imports Kotlin files together, as one compilation of a package: a declaration of each is visible
  /// in every other, and all of them are lowered into one module, named after the first file.
  /// </summary>
  /// <param name="sources">The files, the one that names the module first.</param>
  /// <returns>The module with the warnings of its import, or the diagnostics of why there is none.</returns>
  public static KotlinImportResult Import(IReadOnlyList<KotlinSource> sources) {
    ArgumentNullException.ThrowIfNull(sources);
    if (sources.Count == 0)
      throw new ArgumentException("an import needs a source", nameof(sources));

    var files = new List<KFile>();
    var syntax = new List<Diagnostic>();
    for (var index = 0; index < sources.Count; ++index) {
      var (fileName, text) = sources[index];
      try {
        files.Add(KotlinParser.Parse(text, index));
      } catch (KotlinSyntaxException exception) {
        syntax.Add(Diagnostic.Create(SyntaxError, new SourceRange(fileName, exception.At.Line, exception.At.Column, exception.At.Line, exception.At.Column), exception.Reason));
      }
    }

    if (syntax.Count > 0)
      return new(null, syntax);

    // A file that declares type aliases is read again, each file seeing its own and the public ones (#3830).
    var cyclic = new HashSet<string>(StringComparer.Ordinal);
    if (files.Any(file => file.Declarations.OfType<KTypeAlias>().Any()))
      for (var index = 0; index < files.Count; ++index)
        files[index] = KotlinParser.Parse(sources[index].Text, index, Aliases(files, index, cyclic));

    // A declared Map or Set a HashMap or a HashSet in the JVM's order reaches takes that order: a refused
    // lowering that found such a place is lowered again knowing it, until one finds none new (#2796).
    // A round that meets instantiations of generic classes it did not know lowers the file once more, knowing them.
    var (names, moduleName) = (sources.Select(source => source.FileName).ToList(), ModuleName(sources[0].FileName));
    var ordered = new HashSet<KPosition>();
    // A property whose initializer calls a function that turns out to read or write a global joins the module's initializer (#4661).
    var instances = new List<KTypeRef>();
    var inPlace = new HashSet<KPosition>();
    KotlinLowerer lowerer;
    IrModule module;
    for (var round = 1; ; ++round) {
      lowerer = new KotlinLowerer(names, moduleName, instances) { JavaOrdered = ordered, AssignedInPlace = inPlace, CyclicAliases = cyclic, NamesLinkedHashSet = files.Any(file => file.NamesLinkedHashSet), NamesUShort = files.Any(file => file.NamesUShort) };
      module = lowerer.Lower(files);
      if (lowerer.MissingInstances.Count > 0 && round < KotlinLowerer.InstanceRounds) {
        instances.AddRange(lowerer.MissingInstances);
        continue;
      }

      var refused = lowerer.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
      if (refused ? !lowerer.FoundJavaOrdered : !lowerer.FindAssignedInPlace(module))
        break;
    }

    if (lowerer.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
      return new(null, lowerer.Diagnostics);

    var problems = IrVerifier.Verify(module);
    return problems.Count > 0 ? new(null, [.. lowerer.Diagnostics, .. problems]) : new(module, lowerer.Diagnostics);
  }

  /// <summary>
  /// The type aliases a file sees (#3830): the public ones of every file and its own private ones, each
  /// followed through the aliases it names to a type that is none, nullable where one on the way is. One
  /// that comes back to itself is left out and named in <paramref name="cyclic"/>. The type is named with the imports
  /// of the alias's file, and an import of the file that gives the name something else hides the alias (#4320).
  /// </summary>
  private static Dictionary<string, KTypeRef> Aliases(List<KFile> files, int index, HashSet<string> cyclic) {
    var declared = new Dictionary<string, KTypeRef>(StringComparer.Ordinal);
    for (var other = 0; other < files.Count; ++other)
      foreach (var alias in files[other].Declarations.OfType<KTypeAlias>())
        if (other == index || !alias.Modifiers.Contains("private"))
          declared[alias.Name] = alias.Target with { NamedIn = other };

    var seen = new Dictionary<string, KTypeRef>(StringComparer.Ordinal);
    foreach (var (name, target) in declared) {
      if (files[index].Imports.Any(import => import.EndsWith(" as " + name, StringComparison.Ordinal)
          || import.EndsWith("." + name, StringComparison.Ordinal) && import != files[target.NamedIn!.Value].Package + "." + name))
        continue;

      var type = target;
      var on = new HashSet<string>(StringComparer.Ordinal) { name };
      while (type is { Arguments.Count: 0, IsFunction: false } && declared.TryGetValue(type.Name, out var next)) {
        if (!on.Add(type.Name)) {
          cyclic.Add(name);
          break;
        }

        type = next with { Nullable = next.Nullable || type.Nullable };
      }

      if (!cyclic.Contains(name))
        seen[name] = type;
    }

    return seen;
  }

  /// <summary>The name of the module of a file: its name without extension, every character that cannot be in an identifier replaced by <c>_</c>, the first letter in upper case.</summary>
  /// <param name="fileName">The file's name.</param>
  /// <returns>The name.</returns>
  public static string ModuleName(string fileName) {
    ArgumentNullException.ThrowIfNull(fileName);
    var stem = new string([.. Path.GetFileNameWithoutExtension(fileName).Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_')]);
    if (stem.Length == 0 || char.IsAsciiDigit(stem[0]))
      stem = "Kotlin" + stem;

    return char.ToUpperInvariant(stem[0]) + stem[1..];
  }

}
