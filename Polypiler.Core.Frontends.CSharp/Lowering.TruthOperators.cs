using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>&amp;</c>, <c>|</c> and <c>^</c> of truth values (#3195). C# evaluates both operands, which <c>&amp;&amp;</c> and
/// <c>||</c> do not, so those stand for them only where the operand they may skip neither traps nor does
/// anything; <c>^</c> is the inequality.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// The operation on two truth values, the left one evaluated first; <see langword="null"/> for any other operator or operands.
  /// </summary>
  private IrExpr? TruthOperation(IrBinaryOp op, IrExpr left, IrExpr right, ExpressionSyntax leftSource, ExpressionSyntax rightSource) {
    if (left.Type != IrType.Bool || right.Type != IrType.Bool)
      return null;

    if (op == IrBinaryOp.Xor)
      return new IrBinary(IrBinaryOp.NotEqual, left, right);

    if (op is not (IrBinaryOp.And or IrBinaryOp.Or))
      return null;

    var logical = op == IrBinaryOp.And ? IrBinaryOp.LogicalAnd : IrBinaryOp.LogicalOr;
    if (this.IsQuiet(rightSource, this.EffectsOf(rightSource)))
      return new IrBinary(logical, left, right);

    // The other way round the right operand is always evaluated, and the left one is what it was.
    if (this.IsQuiet(leftSource, this.EffectsOf(rightSource)))
      return new IrBinary(logical, right, left);

    return new IrBinary(IrBinaryOp.NotEqual, new IrBinary(op, Number(left), Number(right)), new IrConst(IrType.I32, 0));

    static IrConditional Number(IrExpr truth) => new(truth, new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0));
  }

  /// <summary>Whether a truth value can be left out or evaluated later: what <see cref="IsStill"/> says of it, or a test of numbers or truth values it says so of.</summary>
  private bool IsQuiet(ExpressionSyntax expression, Effects effects) => expression switch {
    ParenthesizedExpressionSyntax parenthesized => this.IsQuiet(parenthesized.Expression, effects),
    PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not => this.IsQuiet(not.Operand, effects),
    BinaryExpressionSyntax binary when IsTest(binary.Kind()) && this.IsPlain(binary.Left) && this.IsPlain(binary.Right)
      => this.IsQuiet(binary.Left, effects) && this.IsQuiet(binary.Right, effects),
    _ => this.IsStill(expression, effects)
  };

  private static bool IsTest(SyntaxKind kind) => kind is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression
    or SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression or SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression
    or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression;

  /// <summary>Whether an operand is a truth value or a number, whose comparison runs no code of the program.</summary>
  private bool IsPlain(ExpressionSyntax operand) => model.GetTypeInfo(operand).Type?.SpecialType
    is (>= SpecialType.System_Boolean and <= SpecialType.System_UInt64) or SpecialType.System_Single or SpecialType.System_Double;

}
