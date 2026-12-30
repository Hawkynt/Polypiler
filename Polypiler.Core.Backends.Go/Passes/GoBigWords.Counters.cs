using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoBigWords {

  private sealed partial class Body {

    /// <summary>What the counters of the loops around a statement are, those that are a <c>number</c> among them (#3946).</summary>
    private readonly Dictionary<IrLocal, ValueRange> _counters = [];

    /// <summary>The variables whose only value is the one they are declared with, and that value.</summary>
    private readonly Dictionary<IrLocal, IrExpr> _constants = [];

    /// <summary>The variables a lambda or a reference may change where no assignment stands.</summary>
    private readonly HashSet<IrLocal> _shared = [];

    /// <summary>Finds the variables that are never assigned, and those something else than a statement may.</summary>
    /// <param name="writes">The variables the function writes behind their declaration.</param>
    private void Look(Dictionary<IrLocal, int> writes) {
      this._shared.UnionWith(SeenElsewhere(this._function));
      foreach (var declaration in IrBodies.Statements(this._function.Body).OfType<IrDeclare>())
        if (declaration.Initializer is { } value && !writes.ContainsKey(declaration.Local) && !this._shared.Contains(declaration.Local) && !this._constants.TryAdd(declaration.Local, value))
          this._constants.Remove(declaration.Local);
    }

    /// <summary>
    /// The counter of a loop and the values it has in the body: it starts at a constant, goes by one, is written by the
    /// step alone, and the condition bounds it. <see langword="null"/> for any other loop.
    /// </summary>
    /// <param name="condition">The condition, of which one part has to be the test of the counter.</param>
    /// <param name="writes">What the body writes without its step.</param>
    /// <param name="step">The step.</param>
    /// <param name="known">The constants variables hold in front of the loop.</param>
    private (IrLocal Counter, ValueRange Range)? Counted(IrExpr condition, Dictionary<IrLocal, int> writes, IrStmt step, Dictionary<IrLocal, BigInteger> known) {
      (IrLocal Counter, ValueRange Range)? found = null;
      foreach (var test in Parts(condition)) {
        if (test is not { Left: IrLocalRef { Local: var counter }, Right: var limit } || (found is { Counter: var other } && counter != other) || !known.TryGetValue(counter, out var first) || writes.ContainsKey(counter) || this._shared.Contains(counter) || BigInteger.Abs(first) > int.MaxValue)
          continue;

        var start = (Int128)first;
        ValueRange? range = (test.Op, Direction(step, counter)) switch {
          (IrBinaryOp.Less, 1) => this.Most(limit) is { } end ? new(start, end - 1) : null,
          (IrBinaryOp.LessOrEqual, 1) => this.Most(limit) is { } end ? new(start, end) : null,
          (IrBinaryOp.Greater, -1) => this.RangeOf(limit) is { Min: var end } ? new(end + 1, start) : null,
          (IrBinaryOp.GreaterOrEqual, -1) => this.RangeOf(limit) is { Min: var end } ? new(end, start) : null,
          _ => null
        };
        if (range is { } values)
          found = (counter, new(Int128.Max(values.Min, found?.Range.Min ?? values.Min), Int128.Min(values.Max, found?.Range.Max ?? values.Max)));
      }

      return found;

      static IEnumerable<IrBinary> Parts(IrExpr condition) => condition switch {
        IrBinary { Op: IrBinaryOp.LogicalAnd } both => Parts(both.Left).Concat(Parts(both.Right)),
        IrBinary test => [test],
        _ => []
      };
    }

    /// <summary>A whole number no value of an expression is above; <see langword="null"/> where none is known.</summary>
    private Int128? Most(IrExpr value) => value switch {
      IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: var arguments } => arguments.Select(this.Most).Min(),
      IrLocalRef { Local: var local } when this._constants.TryGetValue(local, out var constant) && constant is not IrLocalRef => this.Most(constant),
      _ => this.RangeOf(value)?.Max
    };

    /// <summary>The condition, the body without its step and the step of a loop; none for any other statement.</summary>
    private static (IrExpr? Condition, IReadOnlyList<IrStmt> Body, IrStmt? Step) Loop(IrStmt statement) => statement switch {
      IrFor { Step.Statements: [var last] } loop => (loop.Condition, loop.Body.Statements, last),
      // What a `for` became.
      IrWhile { Body.Statements: [.., var last] } loop => (loop.Condition, [.. loop.Body.Statements.SkipLast(1)], last),
      _ => (null, [], null)
    };

    /// <summary>A whole number a constant is; <see langword="null"/> for a fraction and for anything else.</summary>
    private static BigInteger? Whole(IrExpr value) => value switch {
      IrConst { Type: { IsInteger: true, IsEnum: false } type } constant => IrBigInts.Of(type, constant.Value),
      IrConst { Type.Kind: IrTypeKind.F64 } constant when BitConverter.Int64BitsToDouble(constant.Value) is var number && Math.Truncate(number) == number && Math.Abs(number) <= int.MaxValue => new(number),
      _ => null
    };

  }

}
