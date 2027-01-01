using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The files of an import without what its entries do not need (#4570). Blanks take the place of every
/// declaration left out, so that what stays is at its line and column, and the rest of the import reads
/// source that says no more than it has to.
/// </summary>
internal static class EntrySources {

  /// <summary>The files the entries need.</summary>
  /// <param name="Files">The files with a declaration left, in the order given.</param>
  /// <param name="Usings">The usings for all files that name something there is.</param>
  /// <param name="Host">The full name of the first type the entries name.</param>
  /// <param name="Dropped">The names of usings that name nothing there is, by the path of the file; those of all files under "".</param>
  internal sealed record Needed(IReadOnlyList<CSharpSource> Files, IReadOnlyList<string> Usings, string Host, ILookup<string, string> Dropped);

  /// <summary>Leaves out what the entries do not need.</summary>
  /// <param name="files">The files.</param>
  /// <param name="options">The entries, and what every file uses.</param>
  /// <param name="compile">Makes the compilation of files and usings.</param>
  /// <exception cref="ArgumentException">An entry names nothing, or types of several names.</exception>
  public static Needed Of(IReadOnlyList<CSharpSource> files, CSharpImportOptions options, Func<IReadOnlyList<CSharpSource>, IReadOnlyList<string>, CSharpCompilation> compile) {
    var usings = SourceFiles.Usings(options);
    var compilation = compile(files, usings);
    return Of(files, new SourceModels(compilation), usings, Entries(compilation, options.Entries), compile);
  }

  /// <summary>Leaves out what symbols do not need.</summary>
  /// <param name="files">The files.</param>
  /// <param name="models">The files and the usings as <paramref name="compile"/> makes them.</param>
  /// <param name="usings">What every file uses.</param>
  /// <param name="entries">The symbols, at least one.</param>
  /// <param name="compile">Makes the compilation of files and usings.</param>
  public static Needed Of(IReadOnlyList<CSharpSource> files, SourceModels models, IReadOnlyList<string> usings, IReadOnlyList<ISymbol> entries, Func<IReadOnlyList<CSharpSource>, IReadOnlyList<string>, CSharpCompilation> compile) {
    var reached = Reachability.Of(models, entries);
    var left = new List<CSharpSource>();
    for (var index = 0; index < files.Count; ++index)
      if (Without(models, models.Compilation.SyntaxTrees[index], reached) is { } text)
        left.Add(files[index] with { Text = text });

    return WithoutUsings(left, usings, (entries[0] as INamedTypeSymbol ?? entries[0].ContainingType).ToDisplayString(), compile);
  }

  /// <summary>The symbols that entries name.</summary>
  /// <param name="compilation">The files.</param>
  /// <param name="entries">The entries.</param>
  /// <exception cref="ArgumentException">An entry names nothing, or types of several names.</exception>
  public static IReadOnlyList<ISymbol> Entries(CSharpCompilation compilation, IReadOnlyList<string> entries) {
    var types = compilation.SyntaxTrees.SelectMany(tree => tree.GetRoot().DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax))
      .Where(node => node is BaseTypeDeclarationSyntax and not ExtensionBlockDeclarationSyntax or DelegateDeclarationSyntax).ToLookup(FullName, StringComparer.Ordinal);
    return [.. entries.SelectMany(entry => Symbols(entry, types, compilation))];
  }

  /// <summary>The name of a declared type with its namespaces and the types around it, <c>N.Outer.Inner</c>.</summary>
  private static string FullName(SyntaxNode type) => string.Join('.', type.AncestorsAndSelf().Select(node => node switch {
    BaseTypeDeclarationSyntax named => named.Identifier.ValueText,
    DelegateDeclarationSyntax named => named.Identifier.ValueText,
    BaseNamespaceDeclarationSyntax space => space.Name.ToString(),
    _ => ""
  }).Where(name => name.Length > 0).Reverse());

  /// <summary>The symbols an entry names: a type, or else the members of a name in a type; the overloads of a method are one entry.</summary>
  private static IEnumerable<ISymbol> Symbols(string entry, ILookup<string, SyntaxNode> types, CSharpCompilation compilation) {
    if (Named(entry) is { Count: > 0 } whole)
      return whole;

    if (entry.LastIndexOf('.') is > 0 and var dot && Named(entry[..dot]).SelectMany(type => type.GetMembers(entry[(dot + 1)..])).ToList() is { Count: > 0 } members)
      return members;

    throw new ArgumentException($"the entry '{entry}' names no type and no member of the C# files");

    List<INamedTypeSymbol> Named(string name) {
      var named = types.Where(type => type.Key == name || type.Key.EndsWith("." + name, StringComparison.Ordinal)).ToList();
      // The whole name is that type, whatever others end like it.
      if (named.Exists(type => type.Key == name))
        named.RemoveAll(type => type.Key != name);
      return named.Count < 2 ? [.. named.SelectMany(type => type).Select(type => (INamedTypeSymbol)compilation.GetSemanticModel(type.SyntaxTree).GetDeclaredSymbol(type)!).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)]
        : throw new ArgumentException($"the entry '{entry}' names several types: {string.Join(", ", named.Select(type => type.Key).Order(StringComparer.Ordinal))}");
    }
  }

  /// <summary>The text of a file with blanks for what is not needed, or <see langword="null"/> where nothing of it is.</summary>
  private static string? Without(SourceModels models, SyntaxTree tree, Reachability reached) {
    var root = tree.GetCompilationUnitRoot();
    var model = models.Of(tree);
    var unneeded = new List<SyntaxNode>(root.AttributeLists);
    var kept = root.Usings.Any(used => used.GlobalKeyword.RawKind != 0);
    Members(root.Members);
    return kept ? Blanked(tree.GetText(), unneeded) : null;

    void Members(IEnumerable<MemberDeclarationSyntax> members) {
      foreach (var member in members)
        if (member is BaseNamespaceDeclarationSyntax space) {
          Members(space.Members);
        } else if (!Declared(member).Any(reached.Needs)) {
          unneeded.Add(member);
        } else {
          kept = true;
          if (member is TypeDeclarationSyntax type)
            Members(type.Members);
        }
    }

    IEnumerable<ISymbol> Declared(MemberDeclarationSyntax member) => member is BaseFieldDeclarationSyntax field
      ? field.Declaration.Variables.Select(variable => model.GetDeclaredSymbol(variable)!)
      : model.GetDeclaredSymbol(member) is { } symbol ? [symbol] : [];
  }

  /// <summary>A text with blanks for nodes and the comments before them; directives stay, and what they leave out.</summary>
  private static string Blanked(SourceText text, IReadOnlyList<SyntaxNode> nodes) {
    var characters = text.ToString().ToCharArray();
    foreach (var node in nodes) {
      var stays = node.DescendantTrivia().Where(trivia => trivia.IsDirective || trivia.IsKind(SyntaxKind.DisabledTextTrivia)).Select(trivia => trivia.FullSpan).ToList();
      for (var (index, next) = (node.FullSpan.Start, 0); index < node.FullSpan.End; ++index)
        if (next < stays.Count && index == stays[next].Start)
          index = stays[next++].End - 1;
        else if (!SyntaxFacts.IsNewLine(characters[index]))
          characters[index] = ' ';
    }

    return new(characters);
  }

  /// <summary>
  /// Leaves out the usings that name nothing any more, or never did: a namespace of a package, or one all of
  /// whose types were left out. Where the source needs one of them nevertheless, its use is an error.
  /// </summary>
  private static Needed WithoutUsings(IReadOnlyList<CSharpSource> files, IReadOnlyList<string> usings, string host, Func<IReadOnlyList<CSharpSource>, IReadOnlyList<string>, CSharpCompilation> compile) {
    var compilation = compile(files, usings);
    var dropped = new List<(string Path, string Name)>();
    var left = files.Select((file, index) => file with { Text = Blanked(compilation.SyntaxTrees[index].GetText(), Unresolved(compilation.SyntaxTrees[index], file.Path)) }).ToList();
    var unresolved = usings.Count == 0 ? [] : Unresolved(compilation.SyntaxTrees[files.Count], "").Select(used => compilation.SyntaxTrees[files.Count].GetCompilationUnitRoot().Usings.IndexOf((UsingDirectiveSyntax)used)).ToHashSet();
    return new(left, [.. usings.Where((_, index) => !unresolved.Contains(index))], host, dropped.ToLookup(used => used.Path, used => used.Name));

    List<SyntaxNode> Unresolved(SyntaxTree tree, string path) {
      var model = compilation.GetSemanticModel(tree);
      var found = tree.GetRoot().DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>()
        .Where(used => used.NamespaceOrType.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(name => model.GetSymbolInfo(name).Symbol is null)).ToList<SyntaxNode>();
      dropped.AddRange(found.Select(used => (path, PackageTypes.NameOf(((UsingDirectiveSyntax)used).NamespaceOrType))));
      return found;
    }
  }

}
