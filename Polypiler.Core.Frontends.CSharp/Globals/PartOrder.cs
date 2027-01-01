using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The static initializers of a type whose parts are in several files (#4568). They run in textual order
/// within a part, and C# leaves the order of the parts open (15.5.6.2, 15.2.7): an initializer that needs a
/// static field another file initializes sees its value or the default, by the order in which the files are
/// given to the compiler. Such a one is found here, whether it names the field itself or runs code that does.
/// </summary>
internal sealed class PartOrder {

  private readonly CSharpCompilation _compilation;
  private readonly INamedTypeSymbol _type;
  private readonly Dictionary<ISymbol, SyntaxTree> _places;
  private readonly HashSet<SyntaxNode> _seen = [];
  private readonly Stack<SyntaxNode> _open = new();

  private PartOrder(CSharpCompilation compilation, INamedTypeSymbol type, Dictionary<ISymbol, SyntaxTree> places)
    => (this._compilation, this._type, this._places) = (compilation, type, places);

  /// <summary>The initializers whose value depends on the order of the files, and what each needs.</summary>
  /// <param name="compilation">The files, which compile.</param>
  public static IEnumerable<(SyntaxNode Node, string What)> Unordered(CSharpCompilation compilation) {
    var parts = compilation.SyntaxTrees
      .SelectMany(tree => tree.GetRoot().DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax))
      .OfType<TypeDeclarationSyntax>()
      .Where(part => part.Modifiers.Any(SyntaxKind.PartialKeyword))
      .GroupBy(part => compilation.GetSemanticModel(part.SyntaxTree).GetDeclaredSymbol(part)!, (INamedTypeSymbol type, IEnumerable<TypeDeclarationSyntax> all) => (Type: type, Parts: all.ToList()), SymbolEqualityComparer.Default);
    foreach (var (type, declared) in parts) {
      var initializers = declared.SelectMany(part => Initializers(part, true)).ToList();
      if (initializers.Select(initializer => initializer.SyntaxTree).Distinct().Count() < 2)
        continue;

      var places = initializers.ToDictionary(initializer => compilation.GetSemanticModel(initializer.SyntaxTree).GetDeclaredSymbol(initializer.Parent!)!, initializer => initializer.SyntaxTree, SymbolEqualityComparer.Default);
      foreach (var initializer in initializers)
        if (new PartOrder(compilation, type, places).Needs(initializer) is { } needed)
          yield return (initializer.Value, $"an initializer that needs {needed.Name} of another file, as the parts of {type.Name} have no order");
    }
  }

  /// <summary>The initializers of the fields and automatic properties of a part, either the static ones or those of an object.</summary>
  private static IEnumerable<EqualsValueClauseSyntax> Initializers(TypeDeclarationSyntax part, bool isStatic) => part.Members
    .Where(member => member.Modifiers.Any(SyntaxKind.StaticKeyword) == isStatic && !member.Modifiers.Any(SyntaxKind.ConstKeyword))
    .SelectMany(member => member switch {
      FieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Initializer),
      PropertyDeclarationSyntax property => [property.Initializer],
      _ => []
    })
    .OfType<EqualsValueClauseSyntax>();

  /// <summary>The field or property of another file an initializer reaches, or <see langword="null"/> where it reaches none.</summary>
  private ISymbol? Needs(EqualsValueClauseSyntax initializer) {
    this.Add(initializer);
    while (this._open.TryPop(out var code)) {
      var model = this._compilation.GetSemanticModel(code.SyntaxTree);
      foreach (var node in code.DescendantNodesAndSelf(node => !IsConstant(model, node) && !(node is AnonymousFunctionExpressionSyntax && IsKept(node)))) {
        if (IsConstant(model, node) || node is not (ExpressionSyntax or ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax))
          continue;
        if (model.GetSymbolInfo(node).Symbol is { } symbol && !(symbol is IMethodSymbol && node is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax) && IsKept(node)) && this.Reach(symbol, initializer.SyntaxTree) is { } needed)
          return needed;
        if (node is ExpressionSyntax value && model.GetConversion(value) is { IsUserDefined: true, MethodSymbol: { } conversion })
          this.Reach(conversion, initializer.SyntaxTree);
      }
    }

    return null;
  }

  private static bool IsConstant(SemanticModel model, SyntaxNode node) => node is ExpressionSyntax && model.GetConstantValue(node).HasValue;

  /// <summary>Whether a function value is only kept, as the value of a field or an element of its table: nothing runs it before all fields have their values.</summary>
  private static bool IsKept(SyntaxNode value) {
    var place = value.Parent;
    while (place is ParenthesizedExpressionSyntax or CastExpressionSyntax or MemberAccessExpressionSyntax or InitializerExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax or ExpressionElementSyntax)
      place = place.Parent;
    return place is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax } or PropertyDeclarationSyntax };
  }

  /// <summary>Follows what a piece of code names, and gives it back where it is a field of another file than the initializer's.</summary>
  private ISymbol? Reach(ISymbol named, SyntaxTree place) {
    var symbol = (named is IMethodSymbol { ReducedFrom: { } extension } ? extension : named).OriginalDefinition;
    if (this._places.TryGetValue(symbol, out var tree))
      return tree == place ? null : symbol;

    if (symbol is not (IFieldSymbol or IPropertySymbol or IMethodSymbol) || symbol.ContainingType is not { } owner)
      return null;

    // The first use of another type runs its own static initializers and its static constructor.
    if (!SymbolEqualityComparer.Default.Equals(owner, this._type))
      foreach (var part in Parts(owner)) {
        foreach (var initializer in Initializers(part, true))
          this.Add(initializer);
        foreach (var constructor in part.Members.OfType<ConstructorDeclarationSyntax>().Where(member => member.Modifiers.Any(SyntaxKind.StaticKeyword)))
          this.Add(constructor);
      }

    if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor })
      this.Make(owner);
    if (symbol is not IFieldSymbol)
      foreach (var reference in symbol.DeclaringSyntaxReferences)
        if (reference.GetSyntax() is not TypeDeclarationSyntax and var declaration)
          this.Add(declaration);
    return null;
  }

  /// <summary>Follows what making an object runs, its initializers and those of its bases, and the members a call may select by the object.</summary>
  private void Make(INamedTypeSymbol made) {
    for (var type = made; type is not null; type = type.BaseType?.OriginalDefinition)
      foreach (var part in Parts(type)) {
        foreach (var initializer in Initializers(part, false))
          this.Add(initializer);
        foreach (var member in part.Members.Where(member => member is ConstructorDeclarationSyntax && !member.Modifiers.Any(SyntaxKind.StaticKeyword)
                   || member is BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax && (member.Modifiers.Any(SyntaxKind.OverrideKeyword) || member.Modifiers.Any(SyntaxKind.VirtualKeyword))))
          this.Add(member);
        foreach (var member in type.AllInterfaces.SelectMany(contract => contract.GetMembers()).Select(type.FindImplementationForInterfaceMember).OfType<ISymbol>().SelectMany(member => member.DeclaringSyntaxReferences))
          this.Add(member.GetSyntax());
      }
  }

  private static IEnumerable<TypeDeclarationSyntax> Parts(INamedTypeSymbol type) => type.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax()).OfType<TypeDeclarationSyntax>();

  private void Add(SyntaxNode code) {
    if (this._seen.Add(code))
      this._open.Push(code);
  }

}
