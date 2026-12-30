using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>Span&lt;bool&gt;</c> and <c>ReadOnlySpan&lt;bool&gt;</c> (#3874), which mark what an algorithm has seen. The IR has
/// views of numbers only, but such a span is the whole of a new array everywhere it is accepted - <c>stackalloc</c>,
/// <c>new bool[n]</c>, a collection expression, another such span - so it is that array. What would tell the two
/// apart is refused by name: a part, an array something else holds, which may be null, and a function a caller sees.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a type is a span of truth values.</summary>
  private static bool IsTruthSpan(ITypeSymbol? type)
    => type is INamedTypeSymbol { TypeArguments: [{ SpecialType: SpecialType.System_Boolean }] } named && ViewKind(named) is IrTypeKind.Span or IrTypeKind.ReadOnlySpan;

  /// <summary>What makes a span of truth values, or <see langword="null"/> for an expression that has one or chooses one.</summary>
  private IrExpr? TruthSpan(ExpressionSyntax expression, BoundType info) {
    // A cast is what its operand is: an array something else holds may be null, which casts to an empty span.
    var made = Bare(expression);
    if (made is CastExpressionSyntax cast && !IsTruthSpan(model.GetTypeInfo(cast.Expression).Type))
      made = Bare(cast.Expression);
    else if (IsTruthSpan(info.Type) && made is not (StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax or LiteralExpressionSyntax or DefaultExpressionSyntax or BaseObjectCreationExpressionSyntax))
      return null;

    var array = IrType.Array(IrType.Bool);
    switch (made) {
      case StackAllocArrayCreationExpressionSyntax { Initializer: null, Type: ArrayTypeSyntax { RankSpecifiers: [{ Sizes: [var size] }] } }:
        return new IrNewArray(array, this.Index(size));
      case StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax:
      case CollectionExpressionSyntax collection when !collection.Elements.Any(element => element is SpreadElementSyntax):
        return this.ArrayOf(array, made);
      case ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or InvocationExpressionSyntax when this.IsNewArray(made):
        return this.Natural(made, array);
      // Its arms are converted each, or it is one span already.
      case ConditionalExpressionSyntax or SwitchExpressionSyntax when info.Type is null:
        return null;
      default:
        throw new UnsupportedException(expression, $"{info.ConvertedType!.ToDisplayString()} of anything but a new array");
    }
  }

  /// <summary>Refuses a span of truth values in the signature of a function a caller of the module sees, who would have to pass an array.</summary>
  private static void RefuseTruthSpans(IMethodSymbol method, SyntaxNode node) {
    for (ISymbol symbol = method; symbol is IMethodSymbol or INamedTypeSymbol; symbol = symbol.ContainingSymbol)
      if (symbol.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
        return;

    if (method.Parameters.Select(parameter => parameter.Type).Append(method.ReturnType).FirstOrDefault(IsTruthSpan) is { } span)
      throw new UnsupportedException(node, $"{span.ToDisplayString()} in the signature of a function the module exports");
  }

  /// <summary><c>Length</c>, <c>IsEmpty</c> and <c>Empty</c> of a span of truth values; a range of one is refused, and anything else is <see langword="null"/>.</summary>
  private IrExpr? TruthSpanMember(ExpressionSyntax expression) {
    if (expression is ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: RangeExpressionSyntax }] } && IsTruthSpan(model.GetTypeInfo(expression).Type))
      throw new UnsupportedException(expression, $"a range of a {model.GetTypeInfo(expression).Type!.ToDisplayString()}");

    if (expression is not MemberAccessExpressionSyntax member || model.GetSymbolInfo(member).Symbol is not IPropertySymbol property || !IsTruthSpan(property.ContainingType))
      return null;

    if (property.IsStatic)
      return new IrNewArray(IrType.Array(IrType.Bool), new IrConst(IrType.I32, 0));

    var length = new IrArrayLength(this.Value(member.Expression));
    return property.Name == "Length" ? length : new IrBinary(IrBinaryOp.Equal, length, new IrConst(IrType.I32, 0));
  }

  /// <summary>
  /// Lowers <c>CopyTo</c> of a span of truth values as a statement: a loop over its elements, behind the check of the
  /// base library that the target holds them. Two such spans are the same array or share nothing, so the order does
  /// not matter. <see langword="false"/> for any other call.
  /// </summary>
  private bool TruthCopy(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { Name: "CopyTo" } method || !IsTruthSpan(method.ContainingType))
      return false;

    var copied = ((MemberAccessExpressionSyntax)invocation.Expression).Expression;
    var to = invocation.ArgumentList.Arguments[0].Expression;

    // The call gets the address of a variable, so one that the target assigns is read behind it.
    var source = this.Once(this.Value(copied), into);
    var target = this.Once(this.Value(to), into);
    into.Add(ThrownWhere(new IrBinary(IrBinaryOp.Greater, new IrArrayLength(source), new IrArrayLength(target)), IrExceptionClass.ArgumentException));
    this.CountedRun(source, new IrArrayLength(source), (index, element) => new IrStore(target, index, element), into);
    return true;
  }

}
