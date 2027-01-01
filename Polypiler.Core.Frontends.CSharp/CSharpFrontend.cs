using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Metadata;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Polypiler.Core.IR;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>What importing a source file produced: a module, or the reasons there is none.</summary>
/// <param name="Module">The imported module, or <see langword="null"/> when there are diagnostics.</param>
/// <param name="Diagnostics">Why the source was refused; empty when <paramref name="Module"/> is set.</param>
public sealed record ImportResult(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics) {

  /// <summary>The paths of the files the module was made of: with <see cref="CSharpImportOptions.Entries"/>, those the entries need something of.</summary>
  public IReadOnlyList<string> Files { get; init; } = [];

}

/// <summary>A C# source file to import.</summary>
/// <param name="Path">The name of the file, used in diagnostics.</param>
/// <param name="Text">The text of the file.</param>
public sealed record CSharpSource(string Path, string Text) {

  /// <summary>The preprocessor symbols its project defines.</summary>
  public IReadOnlyList<string> Symbols { get; init; } = [];

}

/// <summary>
/// Imports the prototype subset of C#: static classes of static methods over the integer types of
/// 8 to 64 bits, <c>char</c>, <c>float</c>, <c>double</c>, <c>bool</c> and one-dimensional arrays of
/// the numeric types, with <c>const</c> and <c>static readonly</c> fields as its constants.
/// </summary>
public static class CSharpFrontend {

  /// <summary>The code for an error the C# compiler reports.</summary>
  public const string CompilerError = "PLY1000";

  /// <summary>The registered diagnostic of <see cref="CompilerError"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor CompilerErrorDescriptor = new(CompilerError, DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "csharp.compiler");

  /// <summary>The code for a construct outside the supported subset.</summary>
  public const string Unsupported = "PLY1002";

  /// <summary>The registered diagnostic of <see cref="Unsupported"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedDescriptor = new(Unsupported, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "csharp.subset");

  /// <summary>The code for a constant expression that overflows where overflow is checked.</summary>
  public const string ConstantOverflow = "PLY1003";

  /// <summary>The registered diagnostic of <see cref="ConstantOverflow"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ConstantOverflowDescriptor = new(ConstantOverflow, DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "csharp.constant-overflow");

  /// <summary>The code for files that are no set of sources: none is given, or one path twice.</summary>
  public const string SourceSet = "PLY1004";

  /// <summary>The registered diagnostic of <see cref="SourceSet"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SourceSetDescriptor = new(SourceSet, DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "csharp.source-set");

  /// <summary>The code for the use of a type of a package, which is not read.</summary>
  public const string PackageType = "PLY1007";

  /// <summary>The registered diagnostic of <see cref="PackageType"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor PackageTypeDescriptor = new(PackageType, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "csharp.package");

  /// <summary>
  /// The caveat of a module that converts a number to text or back without a format provider, which
  /// .NET does by the culture of the thread (<c>"a" + 2.5</c> is <c>a2,5</c> under de-DE): the import
  /// fixes it to the invariant culture.
  /// </summary>
  public const string InvariantCulture = "cs-invariant-culture";

  /// <summary>What <see cref="InvariantCulture"/> says.</summary>
  public const string InvariantCultureDescription =
    "a number converted to text or back without a format provider uses the culture of the thread in .NET; the imported code uses the invariant culture";

  /// <summary>
  /// The caveat of a module that declares an exception class of .NET as a class of its own, such as
  /// <c>System.IO.InvalidDataException</c>: a caller outside the module that catches the class of .NET
  /// does not catch the module's; one that catches <c>System.Exception</c> does.
  /// </summary>
  public const string ExceptionClass = "cs-exception-class";

  /// <summary>
  /// The caveat of a module that makes a new array where the source rents one from <c>ArrayPool&lt;T&gt;.Shared</c>:
  /// it has the length asked for and holds zeros, where the array of .NET may be longer and hold what was left in it.
  /// </summary>
  public const string RentedArray = "cs-rented-array";

  /// <summary>
  /// The caveat of a module that disposes a <c>MemoryStream</c> something may still hold: a write to it, or its
  /// length, throws <c>ObjectDisposedException</c> in .NET, and goes on as if nothing had happened here.
  /// </summary>
  public const string DisposedStream = "cs-disposed-stream";

  /// <summary>
  /// The caveat of a module that declares <c>System.IO.Stream</c> and <c>MemoryStream</c> as classes of its own:
  /// every stream is one in memory, closing one is nothing, and where .NET throws <c>IOException</c> -
  /// a seek in front of the beginning, a stream too long - it throws <c>NotSupportedException</c>.
  /// </summary>
  public const string MemoryStream = "cs-memory-stream";

  /// <summary>
  /// The caveat of a module that sorts by a comparison of the source: what the comparison throws, such as an
  /// index out of range, leaves the sort as it is, where .NET wraps it in an <c>InvalidOperationException</c>.
  /// </summary>
  public const string Sort = "cs-sort";

  /// <summary>
  /// The caveat of a module whose source has <c>IReadOnlyList&lt;T&gt;</c>, <c>IReadOnlyCollection&lt;T&gt;</c> or
  /// <c>IList&lt;T&gt;</c>: each is a list there, so a caller passes a list and no array, and can change one it is given.
  /// </summary>
  public const string ListInterface = "cs-list-interface";

  /// <summary>
  /// The caveat of a module whose source asks <c>string.IsNullOrEmpty</c> or <c>IsNullOrWhiteSpace</c>: no string of
  /// the module is <c>null</c>, so they ask for the empty text alone, and a caller has to pass a string.
  /// </summary>
  public const string NullText = "cs-null-text";

  /// <summary>
  /// The caveat of a module that declares <c>System.DateTime</c> or <c>TimeSpan</c> as a struct of its own, a number
  /// of ticks: it is not the date type of the target, which a caller has to convert.
  /// </summary>
  public const string DateTime = "cs-date-time";

  /// <summary>
  /// The caveat of a module in which a public or protected method of a class with a <c>ref</c>, <c>out</c> or <c>in</c>
  /// parameter is a function of the module that only the module calls: code outside of it finds no such method.
  /// </summary>
  public const string MethodByReference = "cs-method-by-reference";

  private static readonly Lazy<MetadataReference> _coreLibrary = new(() => Loaded(typeof(object).Assembly));
  private static readonly Lazy<MetadataReference> _runtime = new(() => Loaded(System.Reflection.Assembly.Load("System.Runtime")));
  private static readonly Lazy<MetadataReference> _console = new(() => Loaded(typeof(Console).Assembly));

  /// <summary>
  /// The collections of .NET outside the core library - <c>SortedDictionary</c>, <c>SortedSet</c>,
  /// <c>LinkedList</c> - which a source may name and the import refuses by name.
  /// </summary>
  private static readonly Lazy<MetadataReference> _collections = new(() => Loaded(typeof(System.Collections.Generic.SortedSet<>).Assembly));

  /// <summary>
  /// LINQ to Objects, and the parallel and queryable LINQ a source may name and the import refuses by
  /// name, with the facade of the runtime their signatures name the core types through.
  /// </summary>
  private static readonly Lazy<MetadataReference[]> _linq = new(() => [
    Loaded(typeof(System.Linq.Enumerable).Assembly),
    Loaded(typeof(System.Linq.ParallelEnumerable).Assembly),
    Loaded(typeof(System.Linq.Queryable).Assembly),
    Loaded(typeof(System.Linq.Expressions.Expression).Assembly),
    Loaded(typeof(System.Collections.Concurrent.Partitioner).Assembly)
  ]);

  /// <summary>HTTP, whose namespace the implicit usings name and whose types the import refuses by name.</summary>
  private static readonly Lazy<MetadataReference> _http = new(() => Loaded(typeof(System.Net.Http.HttpClient).Assembly));

  /// <summary>Imports one C# source file.</summary>
  /// <param name="path">The name of the file, used in diagnostics.</param>
  /// <param name="source">The text of the file.</param>
  /// <returns>The module, or the diagnostics that explain why there is none.</returns>
  public static ImportResult Import(string path, string source) => Import(path, source, false);

  /// <summary>Imports one C# source file under a given default for overflow checking.</summary>
  /// <param name="path">The name of the file, used in diagnostics.</param>
  /// <param name="source">The text of the file.</param>
  /// <param name="checkedByDefault">
  /// Whether arithmetic outside any <c>checked</c> or <c>unchecked</c> traps on overflow, as the
  /// compiler option <c>CheckForOverflowUnderflow</c> makes it.
  /// </param>
  /// <returns>The module, or the diagnostics that explain why there is none.</returns>
  public static ImportResult Import(string path, string source, bool checkedByDefault)
    => Import([new CSharpSource(path, source)], checkedByDefault);

  /// <summary>
  /// Imports the static classes several files declare, whole or in <c>partial</c> parts, as one module: the
  /// files are compiled together, and a method may call a method or read a constant of another file. The
  /// first public class gives the module its name; members of the others are named <c>Class_Member</c>.
  /// </summary>
  /// <param name="files">The files, at least one, in any order; the functions of the module follow the ordinal order of their paths.</param>
  /// <param name="checkedByDefault">Whether arithmetic outside any <c>checked</c> or <c>unchecked</c> traps on overflow.</param>
  /// <returns>The module, or the diagnostics that explain why there is none.</returns>
  public static ImportResult Import(IReadOnlyList<CSharpSource> files, bool checkedByDefault = false) => Import(files, checkedByDefault, []);

  /// <summary>
  /// Imports static classes as <see cref="Import(IReadOnlyList{CSharpSource}, bool)"/> does, with
  /// instantiations of its public generic methods that the class itself does not use: a generic
  /// method is otherwise instantiated only for the type arguments the module uses, and a public one
  /// that nothing instantiates is refused.
  /// </summary>
  /// <param name="files">The files, at least one, in any order; the functions of the module follow the ordinal order of their paths.</param>
  /// <param name="checkedByDefault">Whether arithmetic outside any <c>checked</c> or <c>unchecked</c> traps on overflow.</param>
  /// <param name="instantiations">The instantiations to lower besides those the module uses.</param>
  /// <returns>The module, or the diagnostics that explain why there is none.</returns>
  /// <exception cref="ArgumentException">An instantiation names no generic method of the class, a type that is no type, or another number of type arguments.</exception>
  public static ImportResult Import(IReadOnlyList<CSharpSource> files, bool checkedByDefault, IReadOnlyList<CSharpInstantiation> instantiations)
    => Import(files, new CSharpImportOptions { CheckedByDefault = checkedByDefault, Instantiations = instantiations });

  /// <summary>
  /// Imports a set of files as <see cref="Import(IReadOnlyList{CSharpSource}, bool)"/> does, compiled as
  /// <paramref name="options"/> say. A <c>global using</c> of any file holds for all of them.
  /// </summary>
  /// <param name="files">The files, at least one, in any order; the functions of the module follow the ordinal order of their paths.</param>
  /// <param name="options">What their project says about the compilation.</param>
  /// <returns>The module, or the diagnostics that explain why there is none.</returns>
  /// <exception cref="ArgumentException">An instantiation names no generic method of the class, a type that is no type, or another number of type arguments.</exception>
  public static ImportResult Import(IReadOnlyList<CSharpSource> files, CSharpImportOptions options) {
    ArgumentNullException.ThrowIfNull(files);
    ArgumentNullException.ThrowIfNull(options);
    var sorted = SourceFiles.Sorted(files);
    return SourceFiles.Problems(sorted) is { Count: > 0 } problems ? new(null, problems) : Import(sorted, options, new Dictionary<string, IrIntrinsicOp>());
  }

  /// <summary>
  /// Imports a library of Polypiler's own: the files as <see cref="Import(IReadOnlyList{CSharpSource}, bool)"/>
  /// imports them, the methods <paramref name="intrinsics"/> names being operations of the IR - a call of
  /// one is the operation, and the method is no function of the module.
  /// </summary>
  /// <param name="files">The files of the library, each declaring part of a static class.</param>
  /// <param name="intrinsics">The methods that stand for an operation of the IR, by their names.</param>
  /// <returns>The module, or the diagnostics of what keeps it from being imported.</returns>
  public static ImportResult ImportLibrary(IReadOnlyList<CSharpSource> files, IReadOnlyDictionary<string, IrIntrinsicOp> intrinsics)
    => Import(files, new CSharpImportOptions(), intrinsics);

  private static ImportResult Import(IReadOnlyList<CSharpSource> files, CSharpImportOptions options, IReadOnlyDictionary<string, IrIntrinsicOp> intrinsics) {
    ArgumentNullException.ThrowIfNull(options.Instantiations);
    var language = Language(options);
    var needed = options.Entries.Count == 0
      ? new EntrySources.Needed(files, SourceFiles.Usings(options), "", Array.Empty<string>().ToLookup(_ => ""))
      : EntrySources.Of(files, options, (sources, usings) => Compilation(sources, usings, options, language));
    return Lowered(needed, options, language, intrinsics);
  }

  /// <summary>The version of C# the options name.</summary>
  /// <exception cref="ArgumentException">They name none.</exception>
  internal static LanguageVersion Language(CSharpImportOptions options) {
    var language = LanguageVersion.Latest;
    return options.LanguageVersion is not { } version || LanguageVersionFacts.TryParse(version, out language) ? language : throw new ArgumentException($"'{version}' is no version of C#");
  }

  /// <summary>Imports the files as they are after what is not needed was left out.</summary>
  internal static ImportResult Lowered(EntrySources.Needed needed, CSharpImportOptions options, LanguageVersion language, IReadOnlyDictionary<string, IrIntrinsicOp> intrinsics) {
    var files = needed.Files;
    var compilation = Compilation(SortingSource.Beside(files), needed.Usings, options, language);
    var packages = new PackageTypes(options.Packages, needed.Dropped);
    var errors = compilation.GetDiagnostics()
      .Where(diagnostic => diagnostic.Severity == RoslynSeverity.Error && !IsGeneratedPart(diagnostic))
      .Select(diagnostic => {
        var position = diagnostic.Location.GetLineSpan().StartLinePosition;
        var package = packages.Message(diagnostic);
        return (package is not null ? PackageTypeDescriptor : diagnostic.Id is "CS0220" or "CS0221" ? ConstantOverflowDescriptor : CompilerErrorDescriptor).At(
          package ?? $"{diagnostic.Id}: {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}",
          diagnostic.Location.SourceTree?.FilePath ?? files[0].Path,
          position.Line + 1,
          position.Character + 1);
      })
      .ToList();
    if (errors.Count > 0)
      return new(null, errors);

    var missing = PartOrder.Unordered(compilation).ToList();
    compilation = ScalarPaths.Of(TimeSource.Of(StreamClasses.Of(compilation), missing));
    var model = new BoundModel(compilation.GetSemanticModel(compilation.SyntaxTrees[0]));
    var parts = compilation.SyntaxTrees.Select(tree => (tree.FilePath, model.Of(tree), tree.GetCompilationUnitRoot())).ToList();
    return new Lowering(parts[0].FilePath, model) { Requested = options.Instantiations, Host = needed.Host, Intrinsics = intrinsics, Missing = missing }.Run(parts) with { Files = [.. files.Select(file => file.Path)] };
  }

  /// <summary>The files as the compiler reads them, with the usings of all of them in a file behind them, and the parts of .NET they may name.</summary>
  internal static CSharpCompilation Compilation(IReadOnlyList<CSharpSource> files, IReadOnlyList<string> usings, CSharpImportOptions options, LanguageVersion language) {
    var parsed = usings.Count == 0 ? files : [.. files, SourceFiles.Global(usings)];
    var trees = new SyntaxTree[parsed.Count];
    // A loop its caller works in too: a parallel query would only wait, and many imports at once then hold every thread of the pool.
    Parallel.For(0, trees.Length, index => trees[index] = CSharpSyntaxTree.ParseText(parsed[index].Text, new CSharpParseOptions(language, preprocessorSymbols: parsed[index].Symbols), parsed[index].Path));
    var needsHttp = usings.Any(used => used.Contains("System.Net.Http", StringComparison.Ordinal));
    var needsLinq = needsHttp || usings.Concat(files.Select(file => file.Text)).Any(text => text.Contains("Linq", StringComparison.Ordinal));
    var needsConsole = files.Any(file => file.Text.Contains("Console", StringComparison.Ordinal));
    var references = new List<MetadataReference> { _coreLibrary.Value, _collections.Value };
    if (needsLinq)
      references.AddRange(_linq.Value);
    if (needsHttp)
      references.Add(_http.Value);
    if (needsConsole)
      references.Add(_console.Value);
    if (needsLinq || needsConsole)
      references.Add(_runtime.Value);
    return CSharpCompilation.Create("Imported", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, checkOverflow: options.CheckedByDefault, allowUnsafe: options.AllowUnsafe));
  }

  /// <summary>
  /// Whether an error is CS8795 - a partial method without its implementing part - on a <c>[LibraryImport]</c>
  /// declaration, whose part the interop source generator writes, which the import does not run (#1332).
  /// </summary>
  internal static bool IsGeneratedPart(Microsoft.CodeAnalysis.Diagnostic diagnostic)
    => diagnostic.Id == "CS8795" && diagnostic.Location.SourceTree?.GetRoot().FindNode(diagnostic.Location.SourceSpan) is { } node
      && node.AncestorsAndSelf().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().FirstOrDefault() is { } method
      && method.AttributeLists.SelectMany(list => list.Attributes).Any(attribute => attribute.Name.ToString().Split('.')[^1] is "LibraryImport" or "LibraryImportAttribute");

  /// <summary>
  /// An assembly of the running process as a compiler reference. It is read from memory rather than
  /// from a file, so it is also there in a single-file executable.
  /// </summary>
  private static unsafe MetadataReference Loaded(System.Reflection.Assembly assembly) {
    assembly.TryGetRawMetadata(out var blob, out var length);
    return AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((nint)blob, length)).GetReference();
  }

}
