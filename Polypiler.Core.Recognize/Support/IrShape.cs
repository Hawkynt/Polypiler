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
      (IrNone a, IrNone b) => a.Type == b.Type && a.Missing == b.Missing,
      (IrSome a, IrSome b) => Same(a.Value, b.Value),
      (IrIsNone a, IrIsNone b) => a.Missing == b.Missing && Same(a.Value, b.Value),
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
      (IrCursor a, IrCursor b) => a.Op == b.Op && a.Type == b.Type && All(a.Arguments, b.Arguments),
      (IrAlternative a, IrAlternative b) => Same(a.Chosen, b.Chosen) && Same(a.Original, b.Original),
      _ => false
    };
  }

  private static bool All(IReadOnlyList<IrExpr> left, IReadOnlyList<IrExpr> right)
    => left.Count == right.Count && left.Zip(right).All(pair => Same(pair.First, pair.Second));

  /// <summary>The direct operands of an expression, in the order they are evaluated (<see cref="IrPurity.Operands"/>).</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>Its operands; empty for a leaf.</returns>
  public static IReadOnlyList<IrExpr> Operands(IrExpr expression) => expression switch {
    // The body of a block value is statements, which Nodes walks and a rewrite never replaces (#2019).
    IrBlockValue value => [value.Value],
    _ => IrPurity.Operands(expression)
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

  /// <summary>Whether evaluating an expression changes nothing but may trap (<see cref="IrPurity.IsSideEffectFree"/>).</summary>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="true"/> when it has no effect.</returns>
  public static bool IsSideEffectFree(IrExpr expression) => IrPurity.IsSideEffectFree(expression);

  /// <summary>Whether one node of an expression, its operands aside, has no effect (<see cref="IrPurity.IsSideEffectFreeNode"/>).</summary>
  /// <param name="node">The node.</param>
  /// <returns><see langword="true"/> when the node itself has no effect.</returns>
  public static bool IsSideEffectFreeNode(IrExpr node) => IrPurity.IsSideEffectFreeNode(node);

  /// <summary>Whether an expression has no effect and never traps (<see cref="IrPurity.IsTrapFree"/>).</summary>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="true"/> when it is pure and total.</returns>
  public static bool IsTrapFree(IrExpr expression) => IrPurity.IsTrapFree(expression);

  /// <summary>Whether a load reads a constant table of the module at an index that is always inside it (<see cref="IrPurity.IsTableRead"/>).</summary>
  /// <param name="load">The load.</param>
  /// <returns><see langword="true"/> when the index is provably below the table's length.</returns>
  public static bool IsTableRead(IrArrayLoad load) => IrPurity.IsTableRead(load);

  /// <summary>Whether one node of an expression, its operands aside, never traps (<see cref="IrPurity.IsTrapFreeNode"/>).</summary>
  /// <param name="node">The node.</param>
  /// <returns><see langword="true"/> when the node itself is total.</returns>
  public static bool IsTrapFreeNode(IrExpr node) => IrPurity.IsTrapFreeNode(node);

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
    IrSome some => new IrSome(operands[0], some.Missing),
    IrIsNone test => new IrIsNone(operands[0]) { Missing = test.Missing },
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
    IrCursor operation => operation with { Arguments = operands },
    IrAwait => new IrAwait(operands[0]),
    IrAsync operation => operation with { Arguments = operands },
    IrForeignCall call => call with { Arguments = operands },
    IrVariantOf { Value: not null } made => made with { Value = operands[0] },
    IrVariantTagOf => new IrVariantTagOf(operands[0]),
    IrVariantValue value => value with { Value = operands[0] },
    IrUnionOf made => made with { Value = operands[0] },
    IrUnionTagOf => new IrUnionTagOf(operands[0]),
    IrUnionValue value => value with { Value = operands[0] },
    IrRef => new IrRef(operands[0]),
    IrHost operation => operation with { Arguments = operands },
    IrAlternative => new IrAlternative(operands[0], operands[1]),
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
