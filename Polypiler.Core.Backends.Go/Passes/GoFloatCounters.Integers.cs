using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoFloatCounters {

  /// <summary>The variable that is an integer from the start, which an expression is, itself or as an <c>f64</c>.</summary>
  private static IrLocal? Counter(IrExpr expression) => expression switch {
    IrLocalRef { Local: var local } => local,
    IrConvert { Type.Kind: IrTypeKind.F64, Operand: IrLocalRef { Local: { Type: { IsInteger: true, IsBigInt: false, Bits: <= 32 } } local } } => local,
    _ => null
  };

  /// <summary>
  /// The part for variables that are integers from the start (#4367). They have intervals as the <c>f64</c> ones do, which
  /// the numbers computed from them are bounded by, and keep their type. One that holds any number of its type, as a step
  /// that may wrap around makes it, is not known.
  /// </summary>
  private sealed partial class Counters {

    /// <summary>The variables whose writes are looked at: the floats, and the integers where the function computes with one as a float.</summary>
    private static IEnumerable<IrLocal> Numbers(IrFunction function) {
      var locals = function.Locals.Where(local => !local.IsReference).ToList();
      var integers = locals.Where(local => local.Type is { IsInteger: true, IsBigInt: false, Bits: <= 32 }).Except(function.Parameters).ToHashSet();
      var isRead = integers.Count > 0 && IrTree.Nodes(function.Body).Any(node => node is IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type.IsInteger: true } operand } && IrTree.Nodes(operand).Any(inner => inner is IrLocalRef read && integers.Contains(read.Local)));
      return locals.Where(local => local.Type.Kind == IrTypeKind.F64 || (isRead && integers.Contains(local)));
    }

    /// <summary>The number a step adds, in the type of its variable.</summary>
    private static IrConst One(IrType type) => type.IsInteger ? new(type, 1) : _one;

    /// <summary>What the intervals say of an integer that is a variable, or computed; <see langword="null"/> for any other expression.</summary>
    private Interval? Integral(IrExpr expression, IReadOnlyList<Guard> guards, IrType type) {
      switch (expression) {
        case IrLocalRef { Local: var local }:
          return this._intervals.TryGetValue(local, out var held) ? this.Guarded(local, held, guards) : null;
        // The value from before a step or behind it, both among those the variable holds.
        case IrStep { Target: IrLocalRef { Local: var stepped } }:
          return this._intervals.TryGetValue(stepped, out var all) ? this.Guarded(stepped, all, guards) : null;
        case IrBind bind:
          return this.Operand(bind.Value, guards);
        case IrConvert { Operand: { Type: { IsInteger: true, IsBigInt: false, Bits: <= 32 } } operand }:
          return Inside(this.Operand(operand, guards), type);
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Remainder } binary:
          return Interval.Of(binary.Op, this.Operand(binary.Left, guards), this.Operand(binary.Right, guards)) is { } number ? Inside(number, type) : null;
        default:
          return null;
      }
    }

    /// <summary>The interval of an integer another is computed from. A variable that has none is any number of its type: what is written to it, <c>i = i + 1</c>, may lead back to it.</summary>
    private Interval Operand(IrExpr operand, IReadOnlyList<Guard> guards)
      => operand is IrLocalRef { Local: var local } && !this._intervals.ContainsKey(local) ? Values(local.Type) : this.Whole(operand, guards);

    /// <summary>An interval a type holds; <see langword="null"/> for one that would wrap around in it.</summary>
    private static Interval? Inside(Interval interval, IrType type) => Values(type).With(interval) == Values(type) ? interval : null;

    /// <summary>The interval of a value written to a variable; <see langword="null"/> where nothing is known, which of an integer are all numbers of its type.</summary>
    private Interval? Written(IrLocal local, Write write)
      => this.Of(write.Value, write.Guards) is { } interval && !(local.Type.IsInteger && interval == Values(local.Type)) ? interval : null;

    /// <summary>What a comparison says of an integer variable compared as a float.</summary>
    /// <param name="comparison">The comparison.</param>
    /// <param name="turned">Its operator with the sides exchanged.</param>
    private static IEnumerable<Guard> Converted(IrBinary comparison, IrBinaryOp turned) {
      if (comparison.Left is IrConvert && Counter(comparison.Left) is { } left)
        yield return new(left, comparison.Op, comparison.Right);
      if (comparison.Right is IrConvert && Counter(comparison.Right) is { } right)
        yield return new(right, turned, comparison.Left);
    }

    /// <summary>
    /// What is left of a comparison of a variable that a step moved with it. An integer may have wrapped around: behind a step
    /// up it is still below what bounds it above, but nothing bounds it below any more, and the other way round.
    /// </summary>
    private static bool Outlives(Guard guard, bool down, bool up) => !guard.Local.Type.IsInteger || !(guard.Op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual ? down : up);

    /// <summary>Whether a tree of floats is made of integer variables something is known of.</summary>
    private bool Counts(IrExpr tree) => tree is IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type.IsInteger: true } operand }
      ? IrTree.Nodes(operand).Any(node => node is IrLocalRef { Local: { Type.IsInteger: true } local } && this._intervals.ContainsKey(local))
      : Inner(tree).Any(this.Counts);

    /// <summary>
    /// Whether the checked conversion of a tree is left to O0030, which runs behind this: a sum of integers alone that needs 64
    /// bits. O0030 computes it as well, and knows more of what holds where.
    /// </summary>
    private bool IsLeft(IrConvert conversion, IReadOnlyList<Guard> guards)
      => conversion.Contract == IrConversion.Trap && IsSum(conversion.Operand) && this.Computed(conversion.Operand, guards) != IrType.I32;

    /// <summary>Whether a tree is made of integers and numbers by sums, differences and products.</summary>
    private static bool IsSum(IrExpr tree) => tree is IrConst or IrConvert || (tree is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary && IsSum(binary.Left) && IsSum(binary.Right));

  }

}
