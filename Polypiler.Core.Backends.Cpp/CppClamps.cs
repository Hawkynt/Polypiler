using System;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0001 for the clamps a slice is given that do nothing (#4469): <c>min(0, n)</c> is 0 and <c>max(n, 0)</c> is
/// <c>n</c> where the form of <c>n</c> says that it is not negative, as a length, a clamped position and what is left behind
/// one. It runs behind everything that knows a slice by its clamps.
/// </summary>
internal sealed class CppClamps : CppMapper {

  private readonly CppFillCounts _counts;

  /// <summary>What the view is of whose bounds are being written, which reads its length by itself.</summary>
  private IrExpr? _viewed;

  private CppClamps(CppFillCounts counts) => this._counts = counts;

  /// <summary>The module without the clamps that do nothing.</summary>
  /// <param name="module">The module.</param>
  /// <param name="counts">The fields that count what a block holds, which are never negative.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module, CppFillCounts counts) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(counts);
    var mapper = new CppClamps(counts);
    var changed = module.Functions.Select(function => IrTree.Nodes(function.Body).Any(IsClamp) && mapper.Block(function.Body) is var body && !body.Equals(function.Body) ? function with { Body = body } : function).ToList();
    return changed.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = changed };
  }

  /// <summary>Whether a node is the smaller or the larger of two integers one of which is 0.</summary>
  private static bool IsClamp(IrExpr node) => node is IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Type.IsInteger: true, Arguments: [var first, var second] } && (IsZero(first) || IsZero(second));

  private static bool IsZero(IrExpr expression) => expression is IrConst { Type.IsInteger: true, Value: 0 };

  protected override IrExpr Value(IrExpr expression) {
    if (expression is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments: [var source, _, ..] }) {
      var (outer, written) = (this._viewed, this.Value(source));
      this._viewed = IrTree.Operands(expression).All(OnlyReads) ? source : null;
      var view = IrTree.With(expression, [written, .. IrTree.Operands(expression).Skip(1).Select(this.Value)]);
      this._viewed = outer;
      return view;
    }

    var inside = this.Inside(expression);
    switch (inside) {
      case IrIntrinsic { Op: IrIntrinsicOp.Min, Type.IsInteger: true, Arguments: [var first, var second] }:
        return IsZero(first) && this.IsNatural(second) && this.IsIdle(second) ? first
          : IsZero(second) && this.IsNatural(first) && this.IsIdle(first) ? second
          : inside;
      case IrIntrinsic { Op: IrIntrinsicOp.Max, Type.IsInteger: true, Arguments: [var first, var second] }:
        return IsZero(second) && this.IsNatural(first) ? first
          : IsZero(first) && this.IsNatural(second) ? second
          : inside;
      case IrBinary { Op: IrBinaryOp.Subtract, Type.IsInteger: true, Left: var whole, Right: var none } when IsZero(none):
        return whole;
      default:
        return inside;
    }
  }

  /// <summary>Whether the form of an integer says that it is not negative.</summary>
  private bool IsNatural(IrExpr expression) => expression switch {
    IrConst { Type.IsInteger: true } constant => constant.Value >= 0,
    IrFieldLoad load => this._counts.Most(load.Field) is not null,
    IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var first, var second] } => this.IsNatural(first) && this.IsNatural(second),
    IrIntrinsic { Op: IrIntrinsicOp.Max, Arguments: [var first, var second] } => this.IsNatural(first) || this.IsNatural(second),
    // A position counted from the end, or up to the length: p < 0 ? max(n + p, 0) : min(p, n).
    IrConditional { Condition: IrBinary { Op: IrBinaryOp.Less, Left: var position, Right: var zero }, WhenFalse: IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var kept, var most] } } choice when IsZero(zero) && IsSame(kept, position) && OnlyReads(position)
      => this.IsNatural(choice.WhenTrue) && this.IsNatural(most),
    // What is left behind a clamped position.
    IrBinary { Op: IrBinaryOp.Subtract, Left: var whole, Right: IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var first, var second] } nearer }
      => OnlyReads(nearer) && (IsSame(first, whole) || IsSame(second, whole)) && this.IsNatural(whole) && this.IsNatural(nearer),
    _ => IsLength(expression)
  };

  /// <summary>Whether an integer is the number of elements or characters of something.</summary>
  public static bool IsLength(IrExpr expression) => expression is IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength } or IrCollection { Op: IrCollectionOp.ListCount };

  /// <summary>Whether two expressions are written the same; an operation compares the list of its operands, not what is in it.</summary>
  internal static bool IsSame(IrExpr one, IrExpr other) => one.Equals(other)
    || ((one, other) switch {
      (IrIntrinsic first, IrIntrinsic second) => first.Op == second.Op && first.Type == second.Type,
      (IrCollection first, IrCollection second) => first.Op == second.Op && first.Type == second.Type,
      _ => false
    } && IrTree.Operands(one).Count == IrTree.Operands(other).Count && IrTree.Operands(one).Zip(IrTree.Operands(other)).All(pair => IsSame(pair.First, pair.Second)));

  /// <summary>Whether an expression writes nothing, so that it gives the same each time it stands in one expression.</summary>
  private static bool OnlyReads(IrExpr expression) => IrTree.Nodes(expression).All(node => node is IrFieldLoad or IrGlobalRef || IrPurity.IsSideEffectFreeNode(node));

  /// <summary>Whether an integer may go unread: nothing in it has an effect, and of what may trap there is only the length the view reads itself.</summary>
  private bool IsIdle(IrExpr expression) => IrPurity.IsPure(expression)
    || (IsLength(expression) ? this._viewed is { } viewed && IsSame(IrTree.Operands(expression)[0], viewed)
      : IrPurity.IsSideEffectFreeNode(expression) && IrPurity.IsTrapFreeNode(expression) && IrTree.Operands(expression).All(this.IsIdle));

}
