using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>IReadOnlyList&lt;T&gt;</c>, <c>IReadOnlyCollection&lt;T&gt;</c> and <c>IList&lt;T&gt;</c> (#4049): the list they are
/// given, so a change of the list is seen through them. A new array that nothing else holds becomes a list of its
/// elements; any other array, of which the list would be a copy, is refused, and so is a list of a derived class.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether the source names an interface of a list, which the module has as the list itself.</summary>
  private bool _namesListInterface;

  private static bool IsListInterface(ITypeSymbol? type) => CollectionName(type) is "IReadOnlyList`1" or "IReadOnlyCollection`1" or "IList`1";

  /// <summary>A value of another type as the collection the compiler converts it to.</summary>
  private IrExpr ToList(IrExpr value, IrType list, ExpressionSyntax expression)
    => list.IsList && value.Type.IsArray && value.Type.Element == list.Element && this.IsNewArray(expression)
      ? CollectionOp(IrCollectionOp.ListFromArray, list, value)
      : throw this.OtherCollection(value.Type, expression);

  private UnsupportedException OtherCollection(IrType type, ExpressionSyntax expression) {
    var info = model.GetTypeInfo(expression);
    return new(expression, $"{(type.IsArray ? "an array" : info.Type!.ToDisplayString())} as {info.ConvertedType!.ToDisplayString()}");
  }

  /// <summary>Whether an expression makes an array that nothing else holds.</summary>
  private bool IsNewArray(ExpressionSyntax expression) => Bare(expression) switch {
    ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax => true,
    InvocationExpressionSyntax call => model.GetSymbolInfo(call).Symbol is IMethodSymbol {
      Name: "ToArray", ContainingType.DeclaringSyntaxReferences.IsEmpty: true
    },
    _ => false
  };

  /// <summary><c>list.AsReadOnly()</c> where it is converted to an interface of a list: the list, which it shows.</summary>
  private IrExpr? ReadOnlyWrapped(ExpressionSyntax expression, BoundType info)
    => IsListInterface(info.ConvertedType) && expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "AsReadOnly" } member }
      && this.CollectionOf(member.Expression) is { IsList: true } ? this.Value(member.Expression) : null;

}
