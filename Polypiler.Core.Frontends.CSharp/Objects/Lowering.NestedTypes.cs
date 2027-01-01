using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Types nested in a class that holds objects (#3667). Each is a type of the module like any other, and a class, an
/// interface or an enum also says where it stands (<see cref="IrTypeDeclaration.Nesting"/>). C# lets the code of a
/// nested type use every member of the classes around it, which most targets do not: such a member is internal.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The names in the IR of the types nested in a class whose own name another type has too.</summary>
  private readonly Dictionary<INamedTypeSymbol, string> _nestedNames = new(SymbolEqualityComparer.Default);

  /// <summary>The members of a class that a type nested in it names, and the types such a member shows.</summary>
  private readonly HashSet<ISymbol> _shared = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a member of a class declares a type.</summary>
  private static bool IsType(MemberDeclarationSyntax member) => member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax;

  /// <summary>Whether a type stands in a class that holds objects, directly or in another type that does.</summary>
  private static bool IsInObject(INamedTypeSymbol type) => type.ContainingType is { } outer && (!outer.IsStatic || IsInObject(outer));

  /// <summary>The name of a type in the IR, type arguments aside.</summary>
  private string TypeName(INamedTypeSymbol type) => this._nestedNames.GetValueOrDefault(type.OriginalDefinition) ?? type.Name;

  /// <summary>Names the types nested in classes: a type whose name is not the only one of the module is called after the class around it too, <c>Tree_Node</c>.</summary>
  private void NameNestedTypes(IReadOnlyList<INamedTypeSymbol> types) {
    var names = types.Concat(this._staticClasses).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).ToLookup(type => type.Name);
    foreach (var type in types.Where(type => IsInObject(type) && names[type.Name].Skip(1).Any()))
      this._nestedNames[type] = this.Unused($"{this.TypeName(type.ContainingType)}_{type.Name}");
  }

  /// <summary>Places the classes, interfaces and enums that stand in a class of the module inside it.</summary>
  private void NestTypes() {
    void Nest(INamedTypeSymbol symbol, IrTypeDeclaration type) {
      if (symbol.ContainingType is { } around && this._classes.TryGetValue(around, out var outer))
        type.Nest(new(symbol.Name, outer));
    }

    foreach (var (symbol, type) in this._classes)
      Nest(symbol, type);

    foreach (var (symbol, type) in this._interfaces)
      Nest(symbol, type);

    foreach (var (symbol, type) in this._enums)
      Nest(symbol, type);
  }

  /// <summary>Finds what the code of the types nested in classes names of the classes around them, and what the methods that become functions of the module use.</summary>
  private void FindShared(IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (_, semantics, root) in parts)
      this.FindReferenceCalls(semantics, root);

    foreach (var (_, semantics, root) in parts) {
      foreach (var member in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        this.ShareWithLoose(semantics, member);

      foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>()) {
        var symbol = semantics.GetDeclaredSymbol(type)!;
        if (!IsInObject(symbol))
          continue;

        // A constructor of a derived class calls one of its base class without naming it.
        foreach (var constructor in symbol.BaseType?.InstanceConstructors.Where(constructor => constructor.DeclaredAccessibility == Accessibility.Private) ?? [])
          this.Share(constructor);

        foreach (var node in type.DescendantNodes(node => node == type || node is not TypeDeclarationSyntax).OfType<ExpressionSyntax>())
          if (semantics.GetSymbolInfo(node).Symbol is { Kind: SymbolKind.Field or SymbolKind.Property or SymbolKind.Method } member
              && !SymbolEqualityComparer.Default.Equals(member.ContainingType, symbol) && !IsInherited(node, member))
            this.Share(member);
      }
    }
  }

  /// <summary>Whether an expression names a member of <c>this</c> that a class has from its base class, or is a part or the call of an access that is looked at itself.</summary>
  private static bool IsInherited(ExpressionSyntax node, ISymbol member) => node switch {
    IdentifierNameSyntax { Parent: MemberAccessExpressionSyntax access } name when access.Name == name => true,
    InvocationExpressionSyntax => true,
    IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax } => member is { IsStatic: false, DeclaredAccessibility: not Accessibility.Private },
    _ => false
  };

  /// <summary>Notes a member that code outside its class names, with the types in its signature, which must be as visible as it is.</summary>
  private void Share(ISymbol member) {
    member = Overridden(member);
    if (member.DeclaringSyntaxReferences.IsEmpty || !this._shared.Add(member))
      return;

    foreach (var type in Shown(member))
      this.ShareType(type);
  }

  /// <summary>Notes a type a member shows, with those its base class and its own members show in turn.</summary>
  private void ShareType(ITypeSymbol? type) {
    if (type is IArrayTypeSymbol array) {
      this.ShareType(array.ElementType);
      return;
    }

    if (type is not INamedTypeSymbol named)
      return;

    foreach (var argument in named.TypeArguments)
      this.ShareType(argument);

    if (named.ContainingType is null || named.DeclaringSyntaxReferences.IsEmpty || !this._shared.Add(named.OriginalDefinition))
      return;

    this.ShareType(named.BaseType);
    foreach (var shown in named.GetMembers().Where(member => member.DeclaredAccessibility != Accessibility.Private).SelectMany(Shown))
      this.ShareType(shown);
  }

  /// <summary>The types in the signature of a member.</summary>
  private static IEnumerable<ITypeSymbol> Shown(ISymbol member) => member switch {
    IFieldSymbol field => [field.Type],
    IPropertySymbol property => [property.Type],
    IMethodSymbol method => [method.ReturnType, .. method.Parameters.Select(parameter => parameter.Type)],
    _ => []
  };

  /// <summary>The member that first declared what a member overrides, whose visibility every override shares; the member itself where it overrides none.</summary>
  private static ISymbol Overridden(ISymbol member) {
    while (member is IMethodSymbol { OverriddenMethod: { } replaced })
      member = replaced;

    return member;
  }

  /// <summary>Whether a member or a type the source keeps to a class is used outside it all the same.</summary>
  private bool IsWidened(ISymbol symbol) => this._namedByInitializers.Contains(symbol)
    || this._shared.Contains(Overridden(symbol)) && symbol.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal;

}
