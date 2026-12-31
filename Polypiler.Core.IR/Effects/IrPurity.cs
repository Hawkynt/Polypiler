using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Polypiler.Core.IR;

/// <summary>
/// What evaluating an expression may do, node by node: whether it changes anything and whether it may
/// trap. The effect summaries (<see cref="IrEffects"/>) and the rules of the optimizer, which see it
/// through <c>IrShape</c>, share these facts (ADR 0012).
/// </summary>
public static class IrPurity {

  /// <summary>The direct operands of an expression, in the order they are evaluated.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>Its operands; empty for a leaf.</returns>
  public static IReadOnlyList<IrExpr> Operands(IrExpr expression) => expression switch {
    IrUnary unary => [unary.Operand],
    IrBinary binary => [binary.Left, binary.Right],
    IrConvert conversion => [conversion.Operand],
    IrConditional choice => [choice.Condition, choice.WhenTrue, choice.WhenFalse],
    IrArrayLoad load => [load.Array, load.Index],
    IrArrayLength length => [length.Array],
    IrNewArray creation => [creation.Length],
    IrCall call => call.Arguments,
    IrIntrinsic intrinsic => intrinsic.Arguments,
    IrStep step => [step.Target],
    IrStructNew creation => creation.Arguments,
    IrFieldLoad load => [load.Target],
    IrStructEquals equality => [equality.Left, equality.Right],
    IrNew creation => creation.Arguments,
    IrMethodCall { Target: { } target } call => [target, .. call.Arguments],
    IrMethodCall call => call.Arguments,
    IrReferenceEquals equality => [equality.Left, equality.Right],
    IrTypeTest test => [test.Value],
    IrCast cast => [cast.Value],
    IrAsCast cast => [cast.Value],
    IrSome some => [some.Value],
    IrIsNone test => [test.Value],
    IrUnwrap unwrap => [unwrap.Value],
    IrCoalesce coalesce => [coalesce.Value, coalesce.Fallback],
    IrIsNull test => [test.Value],
    IrBind bind => [bind.Value],
    IrGenericEquals equality => [equality.Left, equality.Right],
    IrGenericCompare order => [order.Left, order.Right],
    IrThrowExpression thrown => [thrown.Exception],
    IrCollection operation => operation.Arguments,
    IrInvoke invocation => [invocation.Callee, .. invocation.Arguments],
    IrBoundMethod { Receiver: { } receiver } => [receiver],
    IrArraySequence sequence => [sequence.Array],
    IrSequence operation => operation.Arguments,
    IrCursor operation => operation.Arguments,
    IrAwait awaited => [awaited.Operand],
    IrAsync operation => operation.Arguments,
    IrForeignCall call => call.Arguments,
    IrVariantOf { Value: { } value } => [value],
    IrVariantTagOf tag => [tag.Value],
    IrVariantValue value => [value.Value],
    IrUnionOf made => [made.Value],
    IrUnionTagOf tag => [tag.Value],
    IrUnionValue value => [value.Value],
    IrRef reference => [reference.Place],
    IrHost operation => operation.Arguments,
    // A walk that asks what is read sees both parts of an alternative (ADR 0400).
    IrAlternative alternative => [alternative.Chosen, alternative.Original],
    _ => []
  };

  /// <summary>Every node of an expression, the expression first.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The nodes in pre-order.</returns>
  public static IEnumerable<IrExpr> Nodes(IrExpr expression) {
    // A stack rather than nested enumerators, which would pass every node up through each level above it.
    var pending = new Stack<IrExpr>();
    pending.Push(expression);
    while (pending.Count > 0) {
      var node = pending.Pop();
      yield return node;
      var operands = Operands(node);
      for (var index = operands.Count - 1; index >= 0; --index)
        pending.Push(operands[index]);
    }
  }

  /// <summary>
  /// Whether evaluating an expression changes nothing but may trap: it calls no function, steps no
  /// variable, allocates nothing and writes no array. Evaluated twice it yields the same value or the
  /// same trap, and evaluated once fewer it is missed by nobody. A read of a global of the module
  /// counts as an effect: what it yields depends on where it stands among the calls and the
  /// assignments of the function, so no rule may move, merge or drop it. So does a read of a field of
  /// an object, which a write through another reference to the object changes.
  /// </summary>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="true"/> when it has no effect.</returns>
  public static bool IsSideEffectFree(IrExpr expression) => Nodes(expression).All(IsSideEffectFreeNode);

  /// <summary>Whether one node of an expression, its operands aside, has no effect: <see cref="IsSideEffectFree"/> holds where it holds for every node.</summary>
  /// <param name="node">The node.</param>
  /// <returns><see langword="true"/> when the node itself has no effect.</returns>
  public static bool IsSideEffectFreeNode(IrExpr node) => node switch {
    IrCall or IrStep or IrNewArray or IrGlobalRef or IrNew or IrMethodCall or IrBind or IrThrowExpression or IrInvoke or IrLambda or IrBoundMethod or IrSequence or IrCursor or IrAwait or IrAsync => false,
    // A block value runs statements, which may write anything (#1994).
    IrForeignCall or IrLastError or IrBlockValue => false,
    // A host operation reads or moves the state of the process, its files, its clocks or its random source (#2574): two of them never merge.
    IrHost => false,
    // A reference binds a place a call may write, and a read through one depends on every write of the program (ADR 0013).
    IrRef or IrRefLoad => false,
    IrFieldLoad load => !load.Target.Type.IsObject,
    // A load through a volatile view or pointer is an event of its own (#146): it never merges, moves or goes.
    IrArrayLoad load => !load.Array.Type.IsVolatile,
    // An operation on a stream reads or moves the stream, whose state every other operation on it sees (#378).
    // A parse of XML reads nothing but its text, yet makes a document of its own, whose nodes two parses never share (#2746).
    IrIntrinsic intrinsic => intrinsic.Type.Representation != IrType.Void && intrinsic.Op is not (IrIntrinsicOp.ArrayOf or IrIntrinsicOp.XmlParse or IrIntrinsicOp.XmlParseEncoded)
      && !intrinsic.Arguments.Any(argument => argument.Type.IsVolatile) && !IrStreams.Touches(intrinsic),
    _ => true
  };

  /// <summary>
  /// Whether an expression has no effect and never traps: constants, variables, the arithmetic that
  /// wraps around, comparisons, conversions between integers that wrap, and the operations of the
  /// IR that are defined on every integer. It may be evaluated any number of times, or not at all.
  /// </summary>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="true"/> when it is pure and total.</returns>
  public static bool IsTrapFree(IrExpr expression) => expression is IrArrayLoad { Array: IrConstRef } load && IsTableRead(load)
    ? IsTrapFree(load.Index)
    : IsTrapFreeNode(expression) && Operands(expression).All(IsTrapFree);

  /// <summary>
  /// Whether a load reads a constant table of the module at an index that is always inside it: the
  /// table cannot change and the index cannot reach past its end, so the load is total. The reference to
  /// the table itself is no value a rule may duplicate, which is why only the load as a whole counts.
  /// </summary>
  /// <param name="load">The load.</param>
  /// <returns><see langword="true"/> when the index is provably below the table's length.</returns>
  public static bool IsTableRead(IrArrayLoad load)
    => load.Array is IrConstRef { Constant: { Type.IsArray: true } table } && UpperBound(load.Index) is { } bound && bound < (ulong)table.Values.Count;

  /// <summary>
  /// The largest value an integer index can have, where its shape bounds it: a non-negative constant, a
  /// non-negative mask, a logical right shift by a constant, or a widening or value-keeping conversion of
  /// one of these; <see langword="null"/> otherwise.
  /// </summary>
  private static ulong? UpperBound(IrExpr index) {
    switch (index) {
      case IrConst { Type.IsInteger: true } constant when IrOperators.Number(constant.Type, constant.Value) >= 0:
        return (ulong)IrOperators.Number(constant.Type, constant.Value);
      case IrBinary { Op: IrBinaryOp.And, Type.IsInteger: true } and:
        return UpperBound(and.Right) is { } right && and.Right is IrConst ? right : UpperBound(and.Left) is { } left && and.Left is IrConst ? left : null;
      case IrBinary { Op: IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical, Right: IrConst { Type.IsInteger: true } count } shift
        when (shift.Op == IrBinaryOp.ShiftRightLogical || !shift.Type.IsSigned) && count.Value > 0 && count.Value < shift.Type.Bits:
        return (1UL << (shift.Type.Bits - (int)count.Value)) - 1;
      case IrConvert { Contract: IrConversion.Wrap, Operand.Type.IsInteger: true, Type.IsInteger: true } conversion:
        // The value survives when it fits the target below its sign bit.
        return UpperBound(conversion.Operand) is { } inner && inner < 1UL << (conversion.Type.Bits - 1) ? inner : null;
      default:
        return null;
    }
  }

  /// <summary>Whether one node of an expression, its operands aside, never traps: <see cref="IsTrapFree"/> holds where it holds for every node.</summary>
  /// <param name="node">The node.</param>
  /// <returns><see langword="true"/> when the node itself is total.</returns>
  public static bool IsTrapFreeNode(IrExpr node) => node switch {
    IrConst or IrBigConst or IrLocalRef => true,
    IrConstRef reference => !reference.Type.IsArray,
    IrUnary unary => unary.Op != IrUnaryOp.NegateChecked,
    IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder, Left.Type.IsInteger: true, Right: IrConst { Type.IsInteger: true } divisor }
      => IsSafeDivisor(divisor),
    IrBinary binary => !IrOperators.Traps(binary.Op) && !((binary.Left.Type.IsInteger || binary.Left.Type.IsBigInt) && binary.Op is IrBinaryOp.Divide or IrBinaryOp.Remainder),
    IrConvert conversion => conversion.Contract == IrConversion.Wrap && !conversion.Operand.Type.IsFloat,
    IrConditional or IrVariantOf or IrVariantTagOf or IrUnionOf or IrUnionTagOf => true,
    // A type test, a test for null or none and a reference comparison have a result for every operand: null is no object of any
    // type, and the test is false for it (#4265).
    IrTypeTest or IrIsNull or IrIsNone or IrReferenceEquals => true,
    IrVariantValue value => value.IsTested,
    IrUnionValue value => value.IsTested,
    // A bit cast keeps every bit and has a result for every operand (#375); its validated form traps.
    IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 or IrIntrinsicOp.BitCast } => true,
    IrIntrinsic { Op: IrIntrinsicOp.TestBit or IrIntrinsicOp.SetBit or IrIntrinsicOp.ClearBit or IrIntrinsicOp.ToggleBit, Arguments: [{ Type.IsInteger: true } value, var position] }
      => IsPosition(position, value.Type.Bits),
    IrIntrinsic intrinsic => intrinsic.Arguments.Count > 0 && intrinsic.Arguments[0].Type.IsInteger && _total.Contains(intrinsic.Op),
    _ => false
  };

  /// <summary>
  /// Whether an integer division by a constant has a result for every dividend: the divisor is not zero
  /// and, for a signed division, not -1, the only divisor whose quotient of the smallest value overflows.
  /// </summary>
  private static bool IsSafeDivisor(IrConst divisor)
    => IrOperators.Number(divisor.Type, divisor.Value) is var number && number != 0 && (!divisor.Type.IsSigned || number != -1);

  /// <summary>
  /// Whether a bit position is always within a width: a constant from 0 to <c>width - 1</c>, or an
  /// integer masked with such a constant, whose result cannot exceed the mask. The single-bit operations
  /// trap only on a position outside the width, so with such a position they are total.
  /// </summary>
  private static bool IsPosition(IrExpr position, int width) {
    static bool Within(IrExpr expression, int width) => expression is IrConst { Type.IsInteger: true } constant
      && IrOperators.Number(constant.Type, constant.Value) is var number && number >= 0 && number < width;

    return Within(position, width)
      || position is IrBinary { Op: IrBinaryOp.And, Type.IsInteger: true } and && (Within(and.Left, width) || Within(and.Right, width));
  }

  /// <summary>The operations on integers that have a result for every operand.</summary>
  private static readonly HashSet<IrIntrinsicOp> _total = [
    IrIntrinsicOp.RotateLeft, IrIntrinsicOp.RotateRight, IrIntrinsicOp.PopCount, IrIntrinsicOp.LeadingZeroCount, IrIntrinsicOp.TrailingZeroCount,
    IrIntrinsicOp.Parity, IrIntrinsicOp.ByteSwap, IrIntrinsicOp.BitReverse, IrIntrinsicOp.Min, IrIntrinsicOp.Max, IrIntrinsicOp.AbsWrap, IrIntrinsicOp.MulHigh,
    IrIntrinsicOp.Sign, IrIntrinsicOp.Log2, IrIntrinsicOp.IsolateLowestSet, IrIntrinsicOp.ClearLowestSet, IrIntrinsicOp.MaskToLowestSet,
    IrIntrinsicOp.HighWord, IrIntrinsicOp.JoinWords, IrIntrinsicOp.Limb, IrIntrinsicOp.WithLimb
  ];

  /// <summary>
  /// Whether an expression may be evaluated anywhere, any number of times or not at all: it has no
  /// effect and never traps (<see cref="IsSideEffectFreeNode"/>, <see cref="IsTrapFreeNode"/>).
  /// </summary>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="true"/> when every node of it has no effect and never traps.</returns>
  public static bool IsPure(IrExpr expression) {
    // Node by node and remembered per node: the passes ask it of an expression and of each of its parts.
    if (_purity.TryGetValue(expression, out var known))
      return known.Value;

    var pure = IsSideEffectFreeNode(expression) && IsTrapFreeNode(expression) && Operands(expression).All(IsPure);
    _purity.AddOrUpdate(expression, new StrongBox<bool>(pure));
    return pure;
  }

  private static readonly ConditionalWeakTable<IrExpr, StrongBox<bool>> _purity = [];

}
