using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>long</c> and <c>ulong</c> as the index and the length of an array (#3098). An index of the IR has 32
/// bits, so one that may not fit is brought to a value no array reaches, where the access traps as in .NET.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The index of an element of an array, of 32 bits.</summary>
  private IrExpr ArrayIndex(ExpressionSyntax expression) {
    var index = this.Value(expression);
    if (index.Type.IsWord)
      return index;

    if (this.FitsInt32(expression))
      return Convert(index, IrType.I32);

    var (least, most) = this.IntervalOf(expression);
    // What exceeds long is an overflow in .NET; as a ulong, a negative index exceeds every array.
    if (index.Type.IsSigned && least < 0)
      index = Convert(index, IrType.U64);
    else if (most > long.MaxValue)
      index = Convert(index, IrType.I64, true);

    // Array.MaxLength is less than int.MaxValue.
    return Convert(new IrIntrinsic(IrIntrinsicOp.Min, index.Type, [index, new IrConst(index.Type, int.MaxValue)]), IrType.I32);
  }

  /// <summary>The length of a new array, of 32 bits: one that exceeds them overflows, as a negative one does.</summary>
  private IrExpr ArrayLength(ExpressionSyntax expression) {
    var length = this.Value(expression);
    return length.Type.IsWord ? length : Convert(length, IrType.I32, !this.FitsInt32(expression));
  }

  private bool FitsInt32(ExpressionSyntax expression) {
    var (least, most) = this.IntervalOf(expression);
    return least >= int.MinValue && most <= int.MaxValue;
  }

}
