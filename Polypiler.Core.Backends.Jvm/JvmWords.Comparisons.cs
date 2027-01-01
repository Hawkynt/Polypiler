using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

internal static partial class JvmWords {

  private sealed partial class Rewriter {

    /// <summary>
    /// A comparison of two numbers below 2^128 of which one is computed as a pair (#3866): their high words decide, and
    /// the low ones where those are the same. <see langword="null"/> where it needs the whole numbers.
    /// </summary>
    private IrExpr? OfPairs(IrBinary comparison) {
      var (left, right) = (comparison.Left, comparison.Right);
      if (!this.Range(left).IsIn(JvmWholeRange.Double) || !this.Range(right).IsIn(JvmWholeRange.Double)
          || !(this.IsMadeOfWords(left) || this.IsMadeOfWords(right)) || !this.IsPair(left) || !this.IsPair(right)
          || IrTree.Nodes(comparison).Any(node => node is IrAwait))
        return null;

      var outer = this.Begin(comparison);
      var words = Compared(comparison.Op, this.Halves(left), this.Halves(right));
      var steps = this.End(outer);
      return steps.Count == 0 ? words : new IrBlockValue(new(steps), words) { Origins = comparison.Origins };
    }

    /// <summary>Whether a number is computed, or held in words or may be: one that is only read whole is compared whole.</summary>
    private bool IsMadeOfWords(IrExpr expression) => expression switch {
      IrBinary or IrUnary or IrBlockValue => true,
      IrLocalRef { Local: var local } => this._pairs.ContainsKey(local) || this._words.ContainsKey(local),
      IrFieldLoad load => facts.MayBePair(load.Field),
      _ => false
    };

    private static IrBinary Compared(IrBinaryOp op, (IrExpr Low, IrExpr High) left, (IrExpr Low, IrExpr High) right) {
      var low = new IrBinary(op, left.Low, right.Low);
      if (op is IrBinaryOp.Equal or IrBinaryOp.NotEqual)
        return new(op == IrBinaryOp.Equal ? IrBinaryOp.LogicalAnd : IrBinaryOp.LogicalOr, new IrBinary(op, left.High, right.High), low);

      // No word is below zero.
      var isLess = op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual;
      var same = new IrBinary(IrBinaryOp.Equal, left.High, right.High);
      if (IsConstant(isLess ? right.High : left.High, 0))
        return new(IrBinaryOp.LogicalAnd, same, low);
      return new(IrBinaryOp.LogicalOr, new IrBinary(isLess ? IrBinaryOp.Less : IrBinaryOp.Greater, left.High, right.High), IsConstant(isLess ? left.High : right.High, 0) ? low : new IrBinary(IrBinaryOp.LogicalAnd, same, low));
    }

  }

}
