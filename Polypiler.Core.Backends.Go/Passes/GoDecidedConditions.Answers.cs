using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// What a condition already says (#4034): a choice between constant texts compared with one is the condition of the
/// choice, <c>typeof name !== "string"</c> of a text that may be missing <c>name == nil</c>; and what the left side of
/// <c>&amp;&amp;</c> or <c>||</c> has answered is not asked again on its right.
/// </summary>
public static partial class GoDecidedConditions {

  private static readonly IrConst _true = new(IrType.Bool, 1);

  private static readonly IrConst _false = new(IrType.Bool, 0);

  private static IrUnary Not(IrExpr condition) => new(IrUnaryOp.LogicalNot, condition);

  /// <summary>Whether a constant text, or a choice between some, is another; <see langword="null"/> where that is no shorter to say.</summary>
  private static IrExpr? Compared(IrExpr text, string other) {
    if (text is IrStrConst constant)
      return constant.Value == other ? _true : _false;

    if (text is not IrConditional { Condition: var condition } choice || Compared(choice.WhenTrue, other) is not { } first || Compared(choice.WhenFalse, other) is not { } second)
      return null;

    return (first, second) switch {
      (IrConst { Value: var one }, IrConst { Value: var two }) when one == two => IrPurity.IsPure(condition) ? first : null,
      (IrConst { Value: 0 }, IrConst) => Not(condition),
      (IrConst, IrConst) => condition,
      (IrConst { Value: 0 }, _) => new IrBinary(IrBinaryOp.LogicalAnd, Not(condition), second),
      (IrConst, _) => new IrBinary(IrBinaryOp.LogicalOr, condition, second),
      (_, IrConst { Value: 0 }) => new IrBinary(IrBinaryOp.LogicalAnd, condition, first),
      (_, IrConst) => new IrBinary(IrBinaryOp.LogicalOr, Not(condition), first),
      _ => null
    };
  }

  /// <summary>
  /// A condition without the tests on its right whose answer its left has given; <see langword="null"/> where there is
  /// none. Neither side may write anything a test reads, but for a variable the left side binds, which stands for its value.
  /// </summary>
  private static IrExpr? Answered(IrBinary logical) {
    if (Bound(logical.Left) is not { } bound || Bound(logical.Right) is not { Count: 0 })
      return null;

    var answers = new List<(IrExpr Test, bool Answer)>();
    Learn(logical.Left, logical.Op == IrBinaryOp.LogicalAnd);
    var right = answers.Count == 0 ? logical.Right : Asked(logical.Right);
    if (ReferenceEquals(right, logical.Right))
      return null;

    var written = logical with { Right = right };
    // What is false behind a left side that may trap is no shorter than the test.
    return right is IrConst ? Walk.Decided(written) : written;

    // The right side runs only where the left is this.
    void Learn(IrExpr condition, bool holds) {
      switch (condition) {
        case IrUnary { Op: IrUnaryOp.LogicalNot, Operand: var operand }:
          Learn(operand, !holds);
          break;
        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } both:
          if ((both.Op == IrBinaryOp.LogicalAnd) != holds)
            break;

          Learn(both.Left, holds);
          Learn(both.Right, holds);
          break;
        default:
          if (Test(condition) is var (test, negated))
            answers.Add((test, holds != negated));
          break;
      }
    }

    IrExpr Asked(IrExpr expression) {
      if (Test(expression) is var (test, negated)) {
        var known = answers.FindIndex(answer => answer.Test == test);
        if (known >= 0)
          return answers[known].Answer != negated ? _true : _false;
      }

      var operands = IrTree.Operands(expression);
      var written = operands.Select(Asked).ToList();
      if (Same(written, operands))
        return expression;

      expression = IrTree.With(expression, written);
      return Walk.Decided(expression) ?? expression;
    }

    // a != b is the negation of a == b, of a NaN as well.
    (IrExpr Test, bool Negated)? Test(IrExpr condition) => condition switch {
      IrIsNull => (Plain(condition), false),
      IrBinary { Op: IrBinaryOp.Equal } => (Plain(condition), false),
      IrBinary { Op: IrBinaryOp.NotEqual } different => (Plain(different with { Op = IrBinaryOp.Equal }), true),
      _ => null
    };

    IrExpr Plain(IrExpr expression) {
      if (expression is IrBind { Value: var value })
        return Plain(value);
      if (expression is IrLocalRef { Local: var local } && bound.TryGetValue(local, out var given))
        return Plain(given);

      var operands = IrTree.Operands(expression);
      var written = operands.Select(Plain).ToList();
      return Same(written, operands) ? expression : IrTree.With(expression, written);
    }
  }

  /// <summary>
  /// The variables an expression binds, by their values, where that is all it writes and each is bound once, in front of
  /// every read of it; <see langword="null"/> for any other expression.
  /// </summary>
  private static Dictionary<IrLocal, IrExpr>? Bound(IrExpr expression) {
    var bound = new Dictionary<IrLocal, IrExpr>();
    var read = new HashSet<IrLocal>();
    foreach (var node in IrTree.Nodes(expression))
      switch (node) {
        case IrBind binding:
          if (read.Contains(binding.Local) || IrTree.Nodes(binding.Value).Any(part => part is IrLocalRef reference && reference.Local == binding.Local) || !bound.TryAdd(binding.Local, binding.Value))
            return null;
          break;
        case IrLocalRef reference:
          read.Add(reference.Local);
          break;
        case IrFieldLoad or IrGlobalRef:
          break;
        default:
          if (!IrPurity.IsSideEffectFreeNode(node))
            return null;
          break;
      }

    return bound;
  }

}
