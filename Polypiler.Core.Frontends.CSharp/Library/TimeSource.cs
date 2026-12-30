using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>DateTime</c> and <c>TimeSpan</c> as structs of the module (#4206), <c>Library/Time.cs</c>: a number of ticks, and
/// what is computed from it. What needs a clock, a time zone, a calendar or a text - <c>Now</c>, <c>ToLocalTime</c>,
/// <c>Parse</c>, <c>ToString</c> - is not declared, and a source that uses it is refused as a use of the type of .NET.
/// </summary>
internal static class TimeSource {

  /// <summary>The path of the tree that declares the structs, and the name of the resource that holds it.</summary>
  private const string Path = "Polypiler.Library.Time.cs";

  private static readonly Lazy<string> _source = new(() => {
    using var reader = new StreamReader(typeof(TimeSource).Assembly.GetManifestResourceStream(Path)!);
    return reader.ReadToEnd();
  });

  /// <summary>Whether a type is the <c>DateTime</c> of the module.</summary>
  public static bool IsTime(INamedTypeSymbol type) => type.Name == nameof(DateTime) && type.DeclaringSyntaxReferences.Any(part => part.SyntaxTree.FilePath == Path);

  /// <summary>Whether a syntax node stands in the tree that declares the structs.</summary>
  public static bool Declares(SyntaxNode node) => node.SyntaxTree.FilePath == Path;

  /// <summary>The compilation with the structs declared, or the same where its source does not name them or uses what they do not have, which is noted.</summary>
  public static CSharpCompilation Of(CSharpCompilation compilation, List<(SyntaxNode Node, string What)> missing)
    => compilation.SyntaxTrees.Any(tree => Names(compilation, tree)) ? DeclaredSource.Beside(compilation, Path, _source.Value, _ => false, missing) : compilation;

  private static bool Names(CSharpCompilation compilation, SyntaxTree tree) {
    var text = tree.ToString();
    if (!text.Contains("DateTime", StringComparison.Ordinal) && !text.Contains("TimeSpan", StringComparison.Ordinal))
      return false;

    var model = compilation.GetSemanticModel(tree);
    return tree.GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>()
      .Any(name => model.GetSymbolInfo(name).Symbol is INamedTypeSymbol { SpecialType: SpecialType.System_DateTime } or INamedTypeSymbol { Name: "TimeSpan", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } });
  }

}
