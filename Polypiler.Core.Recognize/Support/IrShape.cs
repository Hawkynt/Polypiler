using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize;

/// <summary>
/// What a rule has to know about an expression before it may move, merge or drop it: whether two
/// expressions are the same tree, whether evaluating one changes anything, and whether it can trap.
/// </summary>
public static class IrShape {

  /// <summary>Compares expressions by their trees, which the records do not do for their argument lists.</summary>
  public static IEqualityComparer<IrExpr> Comparer { get; } = new TreeComparer();

  /// <summary>Whether two expressions are the same tree: the same nodes with the same operands.</summary>
  /// <param name="left">One expression.</param>
  /// <param name="right">The other.</param>
  /// <returns><see langword="true"/> when they are equal node by node.</returns>
  public static bool Same(IrExpr left, IrExpr right) {
    if (ReferenceEquals(left, right))
      return true;

    if (left.GetType() != right.GetType() || left.Type != right.Type)
      return false;

    return (left, right) switch {
      (IrConst a, IrConst b) => a.Value == b.Value,
      (IrBigConst a, IrBigConst b) => a.Value == b.Value,
      (IrLocalRef a, IrLocalRef b) => a.Local == b.Local,
      (IrConstRef a, IrConstRef b) => ReferenceEquals(a.Constant, b.Constant),
      (IrUnary a, IrUnary b) => a.Op == b.Op && Same(a.Operand, b.Operand),
      (IrBinary a, IrBinary b) => a.Op == b.Op && Same(a.Left, b.Left) && Same(a.Right, b.Right),
      (IrConvert a, IrConvert b) => a.Contract == b.Contract && Same(a.Operand, b.Operand),
      (IrConditional a, IrConditional b) => Same(a.Condition, b.Condition) && Same(a.WhenTrue, b.WhenTrue) && Same(a.WhenFalse, b.WhenFalse),
      (IrArrayLoad a, IrArrayLoad b) => Same(a.Array, b.Array) && Same(a.Index, b.Index),
      (IrArrayLength a, IrArrayLength b) => Same(a.Array, b.Array),
      (IrNewArray a, IrNewArray b) => Same(a.Length, b.Length),
      (IrCall a, IrCall b) => a.Function == b.Function && All(a.Arguments, b.Arguments),
      (IrIntrinsic a, IrIntrinsic b) => a.Op == b.Op && All(a.Arguments, b.Arguments),
      (IrStep a, IrStep b) => a.Increment == b.Increment && a.Postfix == b.Postfix && a.Trap == b.Trap && Same(a.Target, b.Target),
      (IrStructNew a, IrStructNew b) => All(a.Arguments, b.Arguments),
      (IrStructDefault, IrStructDefault) => true,
      (IrFieldLoad a, IrFieldLoad b) => ReferenceEquals(a.Field, b.Field) && Same(a.Target, b.Target),
      (IrStructEquals a, IrStructEquals b) => Same(a.Left, b.Left) && Same(a.Right, b.Right),
      (IrNull, IrNull) => true,
      (IrReferenceEquals a, IrReferenceEquals b) => Same(a.Left, b.Left) && Same(a.Right, b.Right),
      (IrNone a, IrNone b) => a.Type == b.Type,
      (IrSome a, IrSome b) => Same(a.Value, b.Value),
      (IrIsNone a, IrIsNone b) => Same(a.Value, b.Value),
      (IrUnwrap a, IrUnwrap b) => a.IsTested == b.IsTested && Same(a.Value, b.Value),
      (IrCoalesce a, IrCoalesce b) => Same(a.Value, b.Value) && Same(a.Fallback, b.Fallback),
      (IrIsNull a, IrIsNull b) => Same(a.Value, b.Value),
      (IrVariantOf a, IrVariantOf b) => a.Tag == b.Tag && (a.Value is null ? b.Value is null : b.Value is not null && Same(a.Value, b.Value)),
      (IrVariantTagOf a, IrVariantTagOf b) => Same(a.Value, b.Value),
      (IrVariantValue a, IrVariantValue b) => a.Tag == b.Tag && a.IsTested == b.IsTested && Same(a.Value, b.Value),
      (IrUnionOf a, IrUnionOf b) => a.Type == b.Type && a.Member == b.Member && Same(a.Value, b.Value),
      (IrUnionTagOf a, IrUnionTagOf b) => Same(a.Value, b.Value),
      (IrUnionValue a, IrUnionValue b) => a.Member == b.Member && a.IsTested == b.IsTested && Same(a.Value, b.Value),
      (IrBind a, IrBind b) => a.Local == b.Local && Same(a.Value, b.Value),
      (IrGenericEquals a, IrGenericEquals b) => Same(a.Left, b.Left) && Same(a.Right, b.Right),
      (IrGenericCompare a, IrGenericCompare b) => Same(a.Left, b.Left) && Same(a.Right, b.Right),
      (IrCollection a, IrCollection b) => a.Op == b.Op && a.Type == b.Type && All(a.Arguments, b.Arguments),
      (IrSequence a, IrSequence b) => a.Op == b.Op && a.Type == b.Type && All(a.Arguments, b.Arguments),
      _ => false
    };
  }

  private static bool All(IReadOnlyList<IrExpr> left, IReadOnlyList<IrExpr> right)
    => left.Count == right.Count && left.Zip(right).All(pair => Same(pair.First, pair.Second));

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
    IrAwait awaited => [awaited.Operand],
    IrAsync operation => operation.Arguments,
    IrForeignCall call => call.Arguments,
    IrVariantOf { Value: { } value } => [value],
    IrVariantTagOf tag => [tag.Value],
    IrVariantValue value => [value.Value],
    IrUnionOf made => [made.Value],
    IrUnionTagOf tag => [tag.Value],
    IrUnionValue value => [value.Value],
    // The body of a block value is statements, which Nodes walks and a rewrite never replaces (#2019).
    IrBlockValue value => [value.Value],
    _ => []
  };

  /// <summary>
  /// Every node of an expression, the expression first. The nodes of the body of a block value are among
  /// them, before those of its value, as they run: its reads, its calls and its steps count (#2019).
  /// </summary>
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

      if (node is IrBlockValue block) {
        var body = IrStatements.AllExpressions(block.Body).ToList();
        for (var index = body.Count - 1; index >= 0; --index)
          pending.Push(body[index]);
      }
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
    IrCall or IrStep or IrNewArray or IrGlobalRef or IrNew or IrMethodCall or IrBind or IrThrowExpression or IrInvoke or IrLambda or IrBoundMethod or IrSequence or IrAwait or IrAsync => false,
    // A block value runs statements, which may write anything (#1994).
    IrForeignCall or IrLastError or IrBlockValue => false,
    IrFieldLoad load => !load.Target.Type.IsObject,
    IrIntrinsic intrinsic => intrinsic.Type != IrType.Void && intrinsic.Op != IrIntrinsicOp.ArrayOf,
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
    IrVariantValue value => value.IsTested,
    IrUnionValue value => value.IsTested,
    IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 } => true,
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
    IrIntrinsicOp.Sign, IrIntrinsicOp.Log2, IrIntrinsicOp.IsolateLowestSet, IrIntrinsicOp.ClearLowestSet, IrIntrinsicOp.MaskToLowestSet
  ];

  /// <summary>Whether an expression reads a variable.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="local">The variable.</param>
  /// <returns><see langword="true"/> when a node of the expression refers to it.</returns>
  public static bool Reads(IrExpr expression, IrLocal local)
    => Nodes(expression).Any(node => node is IrLocalRef reference && reference.Local == local);

  /// <summary>The variables an expression reads.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>Each variable once.</returns>
  public static IReadOnlyCollection<IrLocal> Locals(IrExpr expression)
    => Nodes(expression).OfType<IrLocalRef>().Select(reference => reference.Local).Distinct().ToList();

  /// <summary>
  /// The expression with every read of a variable replaced, those in the body of a block value included.
  /// A body that writes the variable is refused: what the reads after the write see is not the value.
  /// </summary>
  /// <param name="expression">The expression.</param>
  /// <param name="local">The variable.</param>
  /// <param name="value">What stands for it; the same object for every read.</param>
  /// <returns>The new expression, sharing the nodes that do not read the variable.</returns>
  /// <exception cref="InvalidOperationException">The body of a block value in the expression writes the variable.</exception>
  public static IrExpr Substitute(IrExpr expression, IrLocal local, IrExpr value) => Map(expression, node => node switch {
    IrLocalRef reference when reference.Local == local => value,
    IrBlockValue block when IrStatements.Writes(block.Body).Contains(local)
      => throw new InvalidOperationException($"The body of a block value writes '{local.Name}', which cannot be substituted."),
    IrBlockValue block when IrStatements.AllExpressions(block.Body).Any(expression => Reads(expression, local))
      => block with { Body = (IrBlock)Substitute(block.Body, local, value) },
    _ => null
  });

  /// <summary>A statement with every read of a variable in its expressions and blocks replaced.</summary>
  private static IrStmt Substitute(IrStmt statement, IrLocal local, IrExpr value) => statement is IrBlock block
    ? block with { Statements = [.. block.Statements.Select(inner => Substitute(inner, local, value))] }
    : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => Substitute(expression, local, value))],
      [.. IrTree.Blocks(statement).Select(inner => (IrBlock)Substitute(inner, local, value))]);

  /// <summary>The expression with nodes replaced from the bottom up.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="replace">The replacement of a node, given the node with its operands already mapped, or <see langword="null"/> to keep it.</param>
  /// <returns>The new expression.</returns>
  public static IrExpr Map(IrExpr expression, Func<IrExpr, IrExpr?> replace) {
    var operands = Operands(expression);
    var mapped = operands.Select(operand => Map(operand, replace)).ToList();
    var node = mapped.Where((operand, index) => !ReferenceEquals(operand, operands[index])).Any() ? With(expression, mapped) : expression;
    return replace(node) ?? node;
  }

  /// <summary>An expression with new operands, in the order <see cref="Operands"/> lists them.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="operands">The new operands.</param>
  /// <returns>The expression rebuilt.</returns>
  public static IrExpr With(IrExpr expression, IReadOnlyList<IrExpr> operands) => expression switch {
    IrUnary unary => new IrUnary(unary.Op, operands[0]),
    IrBinary binary => new IrBinary(binary.Op, operands[0], operands[1]),
    IrConvert conversion => conversion with { Operand = operands[0] },
    IrConditional => new IrConditional(operands[0], operands[1], operands[2]),
    IrArrayLoad => new IrArrayLoad(operands[0], operands[1]),
    IrArrayLength => new IrArrayLength(operands[0]),
    IrNewArray creation => creation with { Length = operands[0] },
    IrCall call => call with { Arguments = operands },
    IrIntrinsic intrinsic => intrinsic with { Arguments = operands },
    IrStep step => step with { Target = operands[0] },
    IrStructNew creation => creation with { Arguments = operands },
    IrFieldLoad load => load with { Target = operands[0] },
    IrStructEquals => new IrStructEquals(operands[0], operands[1]),
    IrNew creation => creation with { Arguments = operands },
    IrMethodCall { Target: not null } call => call with { Target = operands[0], Arguments = [.. operands.Skip(1)] },
    IrMethodCall call => call with { Arguments = operands },
    IrReferenceEquals => new IrReferenceEquals(operands[0], operands[1]),
    IrTypeTest test => test with { Value = operands[0] },
    IrCast cast => cast with { Value = operands[0] },
    IrAsCast cast => cast with { Value = operands[0] },
    IrSome => new IrSome(operands[0]),
    IrIsNone => new IrIsNone(operands[0]),
    IrUnwrap unwrap => unwrap with { Value = operands[0] },
    IrCoalesce => new IrCoalesce(operands[0], operands[1]),
    IrIsNull => new IrIsNull(operands[0]),
    IrBind bind => bind with { Value = operands[0] },
    IrGenericEquals => new IrGenericEquals(operands[0], operands[1]),
    IrGenericCompare => new IrGenericCompare(operands[0], operands[1]),
    IrThrowExpression thrown => thrown with { Exception = operands[0] },
    IrCollection operation => operation with { Arguments = operands },
    IrInvoke invocation => invocation with { Callee = operands[0], Arguments = [.. operands.Skip(1)] },
    IrBoundMethod { Receiver: not null } bound => bound with { Receiver = operands[0] },
    IrArraySequence => new IrArraySequence(operands[0]),
    IrSequence operation => operation with { Arguments = operands },
    IrAwait => new IrAwait(operands[0]),
    IrAsync operation => operation with { Arguments = operands },
    IrForeignCall call => call with { Arguments = operands },
    IrVariantOf { Value: not null } made => made with { Value = operands[0] },
    IrVariantTagOf => new IrVariantTagOf(operands[0]),
    IrVariantValue value => value with { Value = operands[0] },
    IrUnionOf made => made with { Value = operands[0] },
    IrUnionTagOf => new IrUnionTagOf(operands[0]),
    IrUnionValue value => value with { Value = operands[0] },
    IrBlockValue value => value with { Value = operands[0] },
    _ => expression
  };

  /// <summary>The number of nodes of an expression.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The count, the expression included.</returns>
  public static int Size(IrExpr expression) => Nodes(expression).Count();

  private sealed class TreeComparer : IEqualityComparer<IrExpr> {

    public bool Equals(IrExpr? x, IrExpr? y) => x is null ? y is null : y is not null && Same(x, y);

    public int GetHashCode(IrExpr obj) => obj switch {
      IrConst constant => HashCode.Combine(constant.Type, constant.Value),
      IrLocalRef reference => reference.Local.GetHashCode(),
      _ => Operands(obj).Aggregate(HashCode.Combine(obj.GetType(), obj.Type), (hash, operand) => HashCode.Combine(hash, this.GetHashCode(operand)))
    };

  }

}
