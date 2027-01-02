using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>The semantic models of a compilation, each made once; several threads may ask at the same time.</summary>
internal sealed class SourceModels(CSharpCompilation compilation) {

  private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _models = new();

  /// <summary>The compilation they are of.</summary>
  public CSharpCompilation Compilation => compilation;

  /// <summary>The model of a tree.</summary>
  public SemanticModel Of(SyntaxTree tree) => this._models.GetOrAdd(tree, static (tree, compilation) => compilation.GetSemanticModel(tree), compilation);

}
