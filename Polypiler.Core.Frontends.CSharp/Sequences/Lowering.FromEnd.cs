using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Elements counted from the end, <c>x[^n]</c> (#3143), of an array, a view, a list or a string: the element at
/// the length less <c>n</c>. That names <c>x</c> twice, so <c>x</c> is something that can be evaluated twice, or,
/// where the element is written, is evaluated in front of the statement.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The <c>n</c> of <c>x[^n]</c>, or <see langword="null"/> for an element counted from the start.</summary>
  private static ExpressionSyntax? CountFromEnd(ElementAccessExpressionSyntax element)
    => element.ArgumentList.Arguments is [{ Expression: PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.IndexExpression } fromEnd }] ? fromEnd.Operand : null;

  private IrArrayLoad ElementIn(IrExpr array, ElementAccessExpressionSyntax element) => new(array, this.IndexIn(array, element));

  /// <summary>The index of the element an access names in what it is taken of: an array, a view, a list or a string.</summary>
  private IrExpr IndexIn(IrExpr source, ElementAccessExpressionSyntax element) {
    if (CountFromEnd(element) is not { } count) {
      var index = element.ArgumentList.Arguments[0].Expression;
      return source.Type.IsList || source.Type.IsString ? this.Index(index) : this.ArrayIndex(index);
    }

    if (!IsRepeatable(source))
      throw new UnsupportedException(element.ArgumentList.Arguments[0], "an index from the end of an expression that is not a variable");

    var effects = this.EffectsOf(count);
    if ((effects.Any || effects.Variables.Count > 0) && !this.IsStill(element.Expression, effects))
      throw new UnsupportedException(element.ArgumentList.Arguments[0], "an index from the end whose count may change what it is counted in");

    IrExpr length = source.Type switch {
      { IsArray: true } => new IrArrayLength(source),
      { IsList: true } => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [source]),
      { IsString: true } => Str(IrIntrinsicOp.StrLength, IrType.I32, source),
      _ => new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [source])
    };
    return new IrBinary(IrBinaryOp.Subtract, length, this.Index(count));
  }

  /// <summary>
  /// The array, the view or the list an element is written in and the index of the element. Where the element is
  /// also read, both are evaluated once, in front of the statement.
  /// </summary>
  private (IrExpr Source, IrExpr Index) Written(IrExpr source, ElementAccessExpressionSyntax element, List<IrStmt> into, bool alsoRead) {
    if (CountFromEnd(element) is not null && (alsoRead || !IsRepeatable(source)))
      source = this.Once(source, into);

    var index = this.IndexIn(source, element);
    return alsoRead ? (this.Once(source, into), this.Once(index, into)) : (source, index);
  }

  /// <summary>
  /// Whether evaluating an expression a second time right after the first gives the same and has no effect: a
  /// variable, a constant, and the fields, the elements and the lengths of these.
  /// </summary>
  private static bool IsRepeatable(IrExpr expression) => expression switch {
    IrGlobalRef or IrRefLoad or IrStrConst => true,
    IrFieldLoad load => IsRepeatable(load.Target),
    IrArrayLoad load => IsRepeatable(load.Array) && IsRepeatable(load.Index),
    IrArrayLength length => IsRepeatable(length.Array),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum => IsRepeatable(sum.Left) && IsRepeatable(sum.Right),
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount } read => read.Arguments.All(IsRepeatable),
    _ => IsSimple(expression)
  };

}
