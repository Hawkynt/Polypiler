using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Structs that write themselves, such as a reader of bits that moves its position, and structs functions take by
/// reference. The struct of the IR is a value no function writes, so one of them that never leaves the variable it
/// is made in is a cursor, as a <c>ref struct</c> is: the compiler enforces that of a <c>ref struct</c>, here every
/// use in the source is looked at.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The structs without <c>ref</c> that are cursors.</summary>
  private readonly HashSet<ISymbol> _stacked = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a struct is a cursor: a <c>ref struct</c>, or one that is only used as one could be.</summary>
  private bool IsCursor((string Path, BoundModel Model, TypeDeclarationSyntax Type) part) => IsRefStruct(part.Type) || this._stacked.Contains(part.Model.GetDeclaredSymbol(part.Type)!);

  /// <summary>Finds the structs that need to be cursors and can be.</summary>
  private void FindStackedStructs(IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts, IEnumerable<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> structs) {
    var possible = new Dictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
    foreach (var (_, semantics, type) in structs)
      if (semantics.GetDeclaredSymbol(type) is { IsGenericType: false } symbol && !this.IsShown(symbol) && HasFormOfCursor(semantics, type))
        possible[symbol] = WritesItself(semantics, type);

    if (possible.Count == 0)
      return;

    // Where a type is named, a variable of it is declared; the other uses are those of the variables.
    var named = possible.Keys.Select(symbol => symbol.Name).ToHashSet();
    var variables = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
    foreach (var (_, semantics, root) in parts)
      foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => named.Contains(name.Identifier.ValueText)))
        if (semantics.GetSymbolInfo(name).Symbol is { } symbol && Named(symbol) is { } type && possible.ContainsKey(type)) {
          if (DeclaredBy(semantics, name, out var isMember) is { } variable) {
            variables.Add(variable);
            if (variable is IParameterSymbol)
              possible[type] = true;
          } else if (!isMember)
            possible.Remove(type);
        }

    var names = variables.Select(variable => variable.Name).ToHashSet();
    foreach (var (_, semantics, root) in parts)
      foreach (var node in root.DescendantNodes().OfType<ExpressionSyntax>())
        if (node is ThisExpressionSyntax || node is IdentifierNameSyntax { Parent: not NameColonSyntax } name && names.Contains(name.Identifier.ValueText)) {
          var symbol = semantics.GetSymbolInfo(node).Symbol;
          var type = node is ThisExpressionSyntax ? semantics.GetTypeInfo(node).Type : symbol is not null && variables.Contains(symbol) ? TypeOf(symbol) : null;
          if (type is not null && possible.ContainsKey(type) && !StaysInPlace(semantics, node, symbol, type))
            possible.Remove(type);
        }

    this._stacked.UnionWith(possible.Where(entry => entry.Value).Select(entry => entry.Key));

    static ISymbol? Named(ISymbol symbol) => symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor ? constructor.ContainingType : symbol as INamedTypeSymbol;
  }

  private static ITypeSymbol TypeOf(ISymbol variable) => variable is ILocalSymbol local ? local.Type : ((IParameterSymbol)variable).Type;

  /// <summary>Whether the declaration of a struct is one a cursor may have.</summary>
  private static bool HasFormOfCursor(BoundModel semantics, TypeDeclarationSyntax type)
    => type is StructDeclarationSyntax { TypeParameterList: null, BaseList: null, AttributeLists.Count: 0 }
      && type.Modifiers.All(modifier => modifier.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword)
      && type.Members.All(member => member is FieldDeclarationSyntax or PropertyDeclarationSyntax or MethodDeclarationSyntax or ConstructorDeclarationSyntax { Initializer: null })
      && type.Members.OfType<ConstructorDeclarationSyntax>().All(constructor => constructor.ParameterList.Parameters.All(parameter => PassingOf(parameter).Count == 0) && OnlyAssigns(semantics, constructor));

  /// <summary>Whether a constructor does nothing but give fields of its struct their values.</summary>
  private static bool OnlyAssigns(BoundModel semantics, ConstructorDeclarationSyntax constructor)
    => (constructor.ExpressionBody is { } arrow ? [arrow.Expression] : constructor.Body?.Statements.Select(statement => (statement as ExpressionStatementSyntax)?.Expression) ?? [])
      .All(expression => expression is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } } assignment
        && semantics.GetSymbolInfo(assignment.Left).Symbol is IFieldSymbol { IsStatic: false } or IPropertySymbol { IsStatic: false });

  /// <summary>Whether a method or a getter of a struct writes a field of it.</summary>
  private static bool WritesItself(BoundModel semantics, TypeDeclarationSyntax type) {
    var symbol = semantics.GetDeclaredSymbol(type)!;
    return type.Members.Where(member => member is MethodDeclarationSyntax or PropertyDeclarationSyntax)
      .SelectMany(member => member.DescendantNodes().OfType<ExpressionSyntax>()).Select(WrittenBy).OfType<ExpressionSyntax>().Any(IsOwn);

    bool IsOwn(ExpressionSyntax place) => Bare(place) switch {
      TupleExpressionSyntax targets => targets.Arguments.Any(target => IsOwn(target.Expression)),
      MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } => true,
      MemberAccessExpressionSyntax access => semantics.GetTypeInfo(access.Expression).Type is { IsValueType: true } && IsOwn(access.Expression),
      IdentifierNameSyntax name => semantics.GetSymbolInfo(name).Symbol is { } written && SymbolEqualityComparer.Default.Equals(written.ContainingType, symbol)
        && written is IFieldSymbol { IsStatic: false } or IPropertySymbol { IsStatic: false } or IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } },
      _ => false
    };
  }

  /// <summary>The variable a name of a struct declares, where that is one a cursor may be in; <see langword="null"/> for any other use of the name.</summary>
  /// <param name="semantics">The model of the file.</param>
  /// <param name="name">The name of the struct.</param>
  /// <param name="isMember">Whether the name is what a static member is reached by, or stands in a creation that is looked at with its variable.</param>
  private static ISymbol? DeclaredBy(BoundModel semantics, IdentifierNameSyntax name, out bool isMember) {
    // Names of namespaces and of outer types in front of it.
    SyntaxNode whole = name;
    while (whole.Parent is QualifiedNameSyntax qualified && qualified.Right == whole || whole.Parent is MemberAccessExpressionSyntax outer && outer.Name == whole)
      whole = whole.Parent;

    isMember = whole.Parent is MemberAccessExpressionSyntax access && access.Expression == whole;
    switch (whole.Parent) {
      case ObjectCreationExpressionSyntax { Initializer: null, Parent: EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } }:
        return LocalOf(declarator);
      case VariableDeclarationSyntax { Variables: [{ Initializer.Value: BaseObjectCreationExpressionSyntax { Initializer: null } } declarator] }:
        return LocalOf(declarator);
      case ParameterSyntax { Parent: ParameterListSyntax { Parent: MethodDeclarationSyntax or LocalFunctionStatementSyntax } } parameter
          when semantics.Inner.GetDeclaredSymbol(parameter) is IParameterSymbol { RefKind: RefKind.Ref or RefKind.In or RefKind.RefReadOnlyParameter } taken && !parameter.Modifiers.Any(SyntaxKind.ThisKeyword) && RunsAtOnce(taken.ContainingSymbol):
        return taken;
      default:
        return null;
    }

    ISymbol? LocalOf(VariableDeclaratorSyntax declarator)
      => declarator.Parent!.Parent is LocalDeclarationStatementSyntax { UsingKeyword.RawKind: 0 } && semantics.GetDeclaredSymbol(declarator) is ILocalSymbol { RefKind: RefKind.None, Type.IsValueType: true } local && RunsAtOnce(local.ContainingSymbol) ? local : null;
  }

  /// <summary>Whether a function runs from its call to its end, without a stop in between.</summary>
  private static bool RunsAtOnce(ISymbol function)
    => function is IMethodSymbol { IsAsync: false } && !function.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax().DescendantNodes().Any(node => node is YieldStatementSyntax));

  /// <summary>Whether a use of a variable of a struct, or of <c>this</c> in one, reaches a member of it or hands it to a function of the source by reference, in the function it belongs to.</summary>
  private static bool StaysInPlace(BoundModel semantics, ExpressionSyntax use, ISymbol? variable, ITypeSymbol type) {
    var function = use.Ancestors().FirstOrDefault(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
    if (function is not null && (variable is null or IParameterSymbol { IsThis: true } || !variable.DeclaringSyntaxReferences[0].GetSyntax().Ancestors().Contains(function)))
      return false;

    return use.Parent switch {
      MemberAccessExpressionSyntax access when access.Expression == use => semantics.GetSymbolInfo(access).Symbol is { ContainingType: { } owner } && SymbolEqualityComparer.Default.Equals(owner, type)
        && (access.Parent is InvocationExpressionSyntax || semantics.GetSymbolInfo(access).Symbol is not IMethodSymbol),
      ArgumentSyntax argument => ParameterOf(semantics, argument) is { RefKind: RefKind.Ref or RefKind.In or RefKind.RefReadOnlyParameter } parameter && SymbolEqualityComparer.Default.Equals(parameter.Type, type),
      _ => false
    };
  }

}
