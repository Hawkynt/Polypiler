using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>A member of a C# type that has code: a method, a constructor, an operator, or a property, an indexer or an event with an accessor of its own.</summary>
/// <param name="Name">Its name with its namespace, its types and the types of its parameters, <c>N.Lz4.Compress(byte[])</c>.</param>
/// <param name="File">The file it stands in.</param>
/// <param name="Line">The 1-based line it begins in.</param>
/// <param name="EndLine">The 1-based line it ends in.</param>
/// <param name="IsGeneric">Whether it is generic itself or stands in a generic type, so that only the use by other code says what it is lowered for.</param>
public sealed record CSharpFunction(string Name, string File, int Line, int EndLine, bool IsGeneric) {

  /// <summary>The 1-based column it begins at.</summary>
  public int Column { get; init; }

  /// <summary>The 1-based column behind its end.</summary>
  public int EndColumn { get; init; }

  /// <summary>The member, in the compilation of the <see cref="CSharpFunctions"/> it is of.</summary>
  internal ISymbol Symbol { get; init; } = null!;

  /// <summary>Whether a place stands in the function.</summary>
  /// <param name="file">The file.</param>
  /// <param name="line">The 1-based line.</param>
  /// <param name="column">The 1-based column.</param>
  public bool Holds(string? file, int line, int column) => file == this.File && (line, column).CompareTo((this.Line, this.Column)) >= 0 && (line, column).CompareTo((this.EndLine, this.EndColumn)) < 0;

  /// <summary>Whether an instantiation names the function.</summary>
  /// <param name="instantiation">The instantiation.</param>
  public bool IsNamed(CSharpInstantiation instantiation) {
    ArgumentNullException.ThrowIfNull(instantiation);
    return this.Symbol.Name == instantiation.Method;
  }

}

/// <summary>
/// The functions of a set of C# files, of which any number can be imported with what they need and nothing
/// else (#4571), as the entries of <see cref="CSharpImportOptions.Entries"/> are. The files are bound once
/// for all these imports, which may run at the same time.
/// </summary>
public sealed class CSharpFunctions {

  private readonly IReadOnlyList<CSharpSource> _files;
  private readonly CSharpImportOptions _options;
  private readonly CSharpCompilation _compilation;
  private readonly SourceModels _models;

  /// <summary>Finds the functions.</summary>
  /// <param name="files">The files, at least one, in any order.</param>
  /// <param name="options">What their project says about the compilation; with entries, the functions are those the entries need.</param>
  /// <exception cref="ArgumentException">An entry names nothing, or types of several names, or the language version is none.</exception>
  public CSharpFunctions(IReadOnlyList<CSharpSource> files, CSharpImportOptions options) {
    ArgumentNullException.ThrowIfNull(files);
    ArgumentNullException.ThrowIfNull(options);
    this._files = SourceFiles.Sorted(files);
    this._options = options;
    this._compilation = CSharpFrontend.Compilation(this._files, SourceFiles.Usings(options), options, CSharpFrontend.Language(options));
    this._models = new SourceModels(this._compilation);
    var needed = options.Entries.Count == 0 ? null : Reachability.Of(this._models, EntrySources.Entries(this._compilation, options.Entries));
    this.All = [.. this._compilation.SyntaxTrees.Take(this._files.Count).SelectMany(this.In).Where(function => needed?.Needs(function.Symbol) != false)];
  }

  /// <summary>The functions, file by file and in the order they are written in.</summary>
  public IReadOnlyList<CSharpFunction> All { get; }

  /// <summary>Imports some of the functions with what they need; what else the files have is neither lowered nor reported.</summary>
  /// <param name="functions">The functions, at least one, of <see cref="All"/>.</param>
  /// <returns>The module, or the diagnostics that explain why there is none.</returns>
  public ImportResult Import(IReadOnlyList<CSharpFunction> functions) {
    ArgumentNullException.ThrowIfNull(functions);
    var language = CSharpFrontend.Language(this._options);
    var needed = EntrySources.Of(this._files, this._models, SourceFiles.Usings(this._options), [.. functions.Select(function => function.Symbol)],
      (sources, usings) => CSharpFrontend.Compilation(sources, usings, this._options, language));
    return CSharpFrontend.Lowered(needed, this._options with {
      Instantiations = [.. this._options.Instantiations.Where(wanted => functions.Any(function => function.IsNamed(wanted)))]
    }, language, new Dictionary<string, Polypiler.Core.IR.IrIntrinsicOp>());
  }

  /// <summary>The functions one of them needs, itself among them.</summary>
  /// <param name="function">A function of <see cref="All"/>.</param>
  public IReadOnlyList<CSharpFunction> NeededBy(CSharpFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    var needed = Reachability.Of(this._models, [function.Symbol]);
    return [.. this.All.Where(other => needed.Needs(other.Symbol))];
  }

  /// <summary>The functions that need a declaration one of some places stands in, such as the places of the refusals of an import.</summary>
  /// <param name="places">The places, each a file with a 1-based line and column; one that is in no declaration of the files says nothing.</param>
  public IReadOnlyList<CSharpFunction> Needing(IEnumerable<(string File, int Line, int Column)> places) {
    ArgumentNullException.ThrowIfNull(places);
    var declared = places.SelectMany(this.DeclaredAt).ToHashSet<ISymbol>(SymbolEqualityComparer.Default);
    if (declared.Count == 0)
      return [];

    var needing = new bool[this.All.Count];
    // A loop its caller works in too: a parallel query would only wait, and many questions at once then hold every thread of the pool.
    Parallel.For(0, needing.Length, index => needing[index] = declared.Any(Reachability.Of(this._models, [this.All[index].Symbol]).Needs));
    return [.. this.All.Where((_, index) => needing[index])];
  }

  /// <summary>What the innermost declaration around a place declares.</summary>
  private IEnumerable<ISymbol> DeclaredAt((string File, int Line, int Column) place) {
    var tree = this._compilation.SyntaxTrees.Take(this._files.Count).FirstOrDefault(tree => tree.FilePath == place.File);
    if (tree is null || place.Line < 1 || place.Line > tree.GetText().Lines.Count)
      return [];

    var line = tree.GetText().Lines[place.Line - 1];
    var member = tree.GetRoot().FindToken(Math.Min(line.Start + Math.Max(place.Column, 1) - 1, line.End)).Parent?.AncestorsAndSelf().FirstOrDefault(node => node is MemberDeclarationSyntax and not (BaseNamespaceDeclarationSyntax or GlobalStatementSyntax or EnumMemberDeclarationSyntax));
    var model = this._models.Of(tree);
    return member is BaseFieldDeclarationSyntax field ? field.Declaration.Variables.Select(variable => model.GetDeclaredSymbol(variable)!)
      : member is not null && model.GetDeclaredSymbol(member) is { } symbol ? [symbol] : [];
  }

  private IEnumerable<CSharpFunction> In(SyntaxTree tree) {
    var model = this._models.Of(tree);
    foreach (var member in tree.GetRoot().DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax).OfType<MemberDeclarationSyntax>())
      if (HasCode(member) && model.GetDeclaredSymbol(member) is { } symbol) {
        var lines = member.GetLocation().GetLineSpan();
        yield return new(symbol.ToDisplayString(), tree.FilePath, lines.StartLinePosition.Line + 1, lines.EndLinePosition.Line + 1, IsGeneric(symbol)) { Column = lines.StartLinePosition.Character + 1, EndColumn = lines.EndLinePosition.Character + 1, Symbol = symbol };
      }
  }

  private static bool HasCode(MemberDeclarationSyntax member) => member switch {
    BaseMethodDeclarationSyntax method => method.Body is not null || method.ExpressionBody is not null,
    PropertyDeclarationSyntax { ExpressionBody: not null } or IndexerDeclarationSyntax { ExpressionBody: not null } => true,
    BasePropertyDeclarationSyntax { AccessorList.Accessors: var accessors } => accessors.Any(accessor => accessor.Body is not null || accessor.ExpressionBody is not null),
    _ => false
  };

  private static bool IsGeneric(ISymbol symbol) => symbol is IMethodSymbol { IsGenericMethod: true } || symbol.ContainingType is { } type && (type.IsGenericType || IsGeneric(type));

}
