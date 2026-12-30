using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>(T[])array.Clone()</c> (#3916): .NET gives the copy as an <c>object</c>, which the cast makes an array again.
/// The two together are a new array with the elements of the first; the call without the cast is refused, as is a
/// cast to an array of another type.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The copy an expression makes of an array with <c>Clone</c>, or <see langword="null"/> for any other expression.</summary>
  private IrExpr? ArrayClone(ExpressionSyntax expression, IrType type) {
    var made = expression switch {
      CastExpressionSyntax cast => cast.Expression,
      BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } cast => cast.Left,
      _ => null
    };
    return made is not null && this.IsClone(made) ? this.Cloned(made, type) : null;
  }

  /// <summary>Whether an expression calls <c>Clone</c> of an array, or chooses between two such calls.</summary>
  private bool IsClone(ExpressionSyntax expression) => Bare(expression) switch {
    ConditionalExpressionSyntax choice => this.IsClone(choice.WhenTrue) && this.IsClone(choice.WhenFalse),
    InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax } call => model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Clone", ContainingType.SpecialType: SpecialType.System_Array },
    _ => false
  };

  private IrExpr Cloned(ExpressionSyntax expression, IrType type) {
    if (Bare(expression) is ConditionalExpressionSyntax choice)
      return new IrConditional(this.Value(choice.Condition), this.Cloned(choice.WhenTrue, type), this.Cloned(choice.WhenFalse, type));

    var whole = ((MemberAccessExpressionSyntax)((InvocationExpressionSyntax)Bare(expression)).Expression).Expression;
    var array = this.Read(whole);
    if (array.Type != type)
      throw new UnsupportedException(expression, $"a clone of {array.Type} as {type}");

    return type.Element!.IsNumeric
      ? new IrIntrinsic(IrIntrinsicOp.ViewToArray, type, [ToView(array, IrType.ReadOnlySpan(type.Element))])
      : Operation(expression, "Array.Clone", IrSequenceOp.ToArray, Operation(expression, "Array.Clone", IrSequenceOp.FromArray, this.Table(array, whole)));
  }

}
