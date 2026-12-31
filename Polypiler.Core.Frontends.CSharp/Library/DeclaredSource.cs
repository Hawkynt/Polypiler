using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Types of .NET a module declares itself, as C# source that is compiled beside the source that names them and
/// lowered like it: the streams (#3950), <c>DateTime</c> and <c>TimeSpan</c> (#4206).
/// </summary>
internal static class DeclaredSource {

  /// <summary>
  /// The compilation with a file of declarations added, less the members nothing uses; the same compilation where
  /// the source does not compile against them, which then names the types of .NET and is refused as that.
  /// </summary>
  /// <param name="compilation">The source, which compiles against .NET.</param>
  /// <param name="path">The path of the declarations, which no diagnostic names.</param>
  /// <param name="source">The declarations.</param>
  /// <param name="isAlwaysThere">Whether a type or a member stays where the source does not use it.</param>
  /// <param name="missing">Where given, what the source uses and the declarations do not have.</param>
  /// <returns>The compilation to import.</returns>
  public static CSharpCompilation Beside(CSharpCompilation compilation, string path, string source, Func<SyntaxNode, bool> isAlwaysThere, List<(SyntaxNode Node, string What)>? missing = null) {
    var tree = CSharpSyntaxTree.ParseText(source, (CSharpParseOptions)compilation.SyntaxTrees[0].Options, path);
    var declared = compilation.AddSyntaxTrees(tree);
    var errors = declared.GetDiagnostics().Where(diagnostic => diagnostic.Severity == RoslynSeverity.Error && !CSharpFrontend.IsGeneratedPart(diagnostic)).ToList();
    if (errors.Count == 0)
      return compilation.AddSyntaxTrees(tree.WithRootAndOptions(Used(declared, tree, isAlwaysThere), tree.Options));

    missing?.AddRange(errors.Select(error => Missing(compilation, error.Location)).DistinctBy(entry => entry.What));
    return compilation;
  }

  /// <summary>What a place of the source is in .NET, where the declarations have nothing for it: the member it names, or a value and the type it becomes.</summary>
  private static (SyntaxNode Node, string What) Missing(CSharpCompilation compilation, Location place) {
    var node = place.SourceTree!.GetRoot().FindNode(place.SourceSpan, getInnermostNodeForTie: true);
    var model = compilation.GetSemanticModel(place.SourceTree);
    return (node, model.GetSymbolInfo(node).Symbol switch {
      IMethodSymbol { MethodKind: MethodKind.Constructor } made => made.ContainingType.ToDisplayString(),
      { ContainingType: { DeclaringSyntaxReferences.IsEmpty: true } owner, Name: var name } => $"{owner.ToDisplayString()}.{name}",
      _ => $"{node} as {model.GetTypeInfo(node).ConvertedType?.ToDisplayString()}"
    });
  }

  /// <summary>The declarations without the types and members nothing uses. The fields of an object are there with it.</summary>
  private static SyntaxNode Used(CSharpCompilation compilation, SyntaxTree tree, Func<SyntaxNode, bool> isAlwaysThere) {
    var root = tree.GetRoot();
    var own = compilation.GetSemanticModel(tree);
    var members = root.DescendantNodes().Where(node => node is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or BaseTypeDeclarationSyntax)
      .ToDictionary(node => own.GetDeclaredSymbol(node)!, node => node, SymbolEqualityComparer.Default);
    var used = new HashSet<SyntaxNode>(members.Values.Where(isAlwaysThere));
    var open = new Stack<SyntaxNode>(used);
    foreach (var file in compilation.SyntaxTrees.Where(file => file != tree))
      Follow(compilation.GetSemanticModel(file), file.GetRoot());
    while (open.TryPop(out var member))
      if (member is TypeDeclarationSyntax type)
        foreach (var field in type.Members.OfType<FieldDeclarationSyntax>())
          Follow(own, field);
      else
        Follow(own, member);

    return root.RemoveNodes(members.Values.Where(member => !used.Contains(member)), SyntaxRemoveOptions.KeepNoTrivia)!;

    void Follow(SemanticModel model, SyntaxNode node) {
      foreach (var symbol in node.DescendantNodes().OfType<CSharpSyntaxNode>().Select(inner => model.GetSymbolInfo(inner).Symbol))
        for (var reached = symbol?.OriginalDefinition; reached is not null; reached = reached.ContainingType)
          if (members.TryGetValue(reached, out var member) && used.Add(member))
            open.Push(member);
    }
  }

}
