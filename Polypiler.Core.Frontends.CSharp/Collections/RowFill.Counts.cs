using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>Whether the bound of a loop is the number of rows, at every test of it.</summary>
internal sealed partial class RowFill {

  /// <summary>
  /// Whether a bound is the number of rows: the length of the array, the same constant, or the same
  /// expression, whose variables and members nothing writes from the creation to the end of the loop.
  /// </summary>
  private bool IsCount(ExpressionSyntax bound, StatementSyntax loop, ExpressionSyntax? counted = null) {
    if (counted is null && bound is MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" } length && this.IsRows(length.Expression))
      return true;

    var named = new List<ISymbol>();
    return this.IsSame(bound, counted ?? count, named) && this.IsSteadyUntil(named, loop);
  }

  /// <summary>Whether nothing writes some variables and members from the creation to the end of a statement.</summary>
  private bool IsSteadyUntil(IReadOnlyList<ISymbol?> named, StatementSyntax last) {
    var (block, from) = this._region;
    var end = block.Statements.First(statement => statement.Span.End >= last.Span.End);
    var region = block.Statements.Skip(from).TakeWhile(statement => statement.SpanStart <= end.SpanStart).ToArray();
    if (named.Any(symbol => symbol is IFieldSymbol or IPropertySymbol && region.Any(statement => WritesOf(statement, symbol).Any())))
      return false;

    var flow = model.AnalyzeDataFlow(region[0], end)!;
    return !named.Intersect(flow.WrittenInside.Concat(flow.Captured), SymbolEqualityComparer.Default).Any();
  }

  private static ExpressionSyntax Bare(ExpressionSyntax expression) {
    while (expression is ParenthesizedExpressionSyntax inner)
      expression = inner.Expression;

    return expression;
  }

  /// <summary>Whether two expressions have one value as long as no one writes the variables and members they name, which are added to a list.</summary>
  private bool IsSame(ExpressionSyntax left, ExpressionSyntax right, List<ISymbol> named) {
    (left, right) = (Bare(left), Bare(right));
    if (model.GetConstantValue(left) is { HasValue: true, Value: var value })
      return model.GetConstantValue(right) is { HasValue: true, Value: var other } && Equals(value, other);

    switch (left, right) {
      case (CastExpressionSyntax { Type: PredefinedTypeSyntax type } cast, CastExpressionSyntax { Type: PredefinedTypeSyntax same } twin):
        return type.Keyword.IsKind(same.Keyword.Kind()) && this.IsSame(cast.Expression, twin.Expression, named);
      case (BinaryExpressionSyntax binary, BinaryExpressionSyntax twin):
        return binary.IsKind(twin.Kind()) && this.IsSame(binary.Left, twin.Left, named) && this.IsSame(binary.Right, twin.Right, named);
      case (IdentifierNameSyntax or MemberAccessExpressionSyntax, IdentifierNameSyntax or MemberAccessExpressionSyntax)
        when model.GetSymbolInfo(left).Symbol is { } symbol && this.Is(right, symbol):
        named.Add(symbol);
        return symbol switch {
          ILocalSymbol { RefKind: RefKind.None } => true,
          IParameterSymbol { RefKind: RefKind.None } => !IsKeptByObject(model, left),
          IPropertySymbol { Name: "Length" } when IsMeasurable(symbol.ContainingType) => this.IsSameOwner(left, right, named),
          IFieldSymbol { IsStatic: true, IsReadOnly: true } => true,
          IFieldSymbol or IPropertySymbol => IsFixed(symbol) && this.IsSameOwner(left, right, named),
          _ => false
        };
      default:
        return false;
    }
  }

  /// <summary>Whether two names mean a member of one object: of this one, or of what two equal expressions give.</summary>
  private bool IsSameOwner(ExpressionSyntax left, ExpressionSyntax right, List<ISymbol> named)
    => IsOwn(left) && IsOwn(right) || left is MemberAccessExpressionSyntax { Expression: var one } && right is MemberAccessExpressionSyntax { Expression: var other } && !IsOwn(left) && !IsOwn(right) && this.IsSame(one, other, named);

  /// <summary>Whether a type has one length for good: an array, a string or a span.</summary>
  private static bool IsMeasurable(INamedTypeSymbol type) => type is { SpecialType: SpecialType.System_Array or SpecialType.System_String } or { ContainingNamespace.Name: "System", Name: "Span" or "ReadOnlySpan" };

  /// <summary>
  /// Whether a member of a class or a <c>readonly</c> struct keeps the value its constructor gives it: a <c>readonly</c> field, an
  /// auto-property without a setter, or a private one that is written in the constructors alone.
  /// </summary>
  private static bool IsFixed(ISymbol member) {
    var type = member.ContainingType;
    if (type is not ({ TypeKind: TypeKind.Class } or { TypeKind: TypeKind.Struct, IsReadOnly: true }) || !IsOwnMember(member))
      return false;

    if (member is IFieldSymbol { IsReadOnly: true } or IPropertySymbol { SetMethod: null or { IsInitOnly: true } })
      return true;

    return member is IFieldSymbol { DeclaredAccessibility: Accessibility.Private } or IPropertySymbol { SetMethod.DeclaredAccessibility: Accessibility.Private }
      && type.DeclaringSyntaxReferences.SelectMany(part => WritesOf(part.GetSyntax(), member)).All(write => IsOwn(write) && write.Parent is not RefExpressionSyntax
        && write.Ancestors().First(outer => outer is MemberDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax) is ConstructorDeclarationSyntax { Parent: var owner }
        && type.DeclaringSyntaxReferences.Any(part => part.GetSyntax() == owner));
  }

  /// <summary>The expressions below a node that write something of the name of a member, or may.</summary>
  private static IEnumerable<ExpressionSyntax> WritesOf(SyntaxNode node, ISymbol member)
    => node.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => name.Identifier.Text == member.Name)
      .Select(name => name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : (ExpressionSyntax)name)
      .Where(target => target.Parent switch {
        AssignmentExpressionSyntax store => store.Left == target,
        PrefixUnaryExpressionSyntax prefix => prefix.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression or SyntaxKind.AddressOfExpression,
        PostfixUnaryExpressionSyntax postfix => postfix.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression,
        ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None) || argument.Parent is TupleExpressionSyntax,
        RefExpressionSyntax => true,
        _ => false
      });

  /// <summary>Whether a name is a parameter of a primary constructor, which any member may write between two reads.</summary>
  private static bool IsKeptByObject(SemanticModel model, ExpressionSyntax name)
    => model.GetSymbolInfo(name).Symbol is IParameterSymbol parameter && parameter.ContainingSymbol.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is TypeDeclarationSyntax);

}
