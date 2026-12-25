using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0030 that reads the conditions of loops: an <c>f64</c> variable the step of a loop writes and
/// its condition bounds, <c>for (let i = 0; i &lt; s.length; i += 2)</c>, holds the whole numbers of an interval and
/// becomes an <c>i32</c> or <c>i64</c>. <see cref="IrIntegralFloats"/>, which runs behind it, then computes the
/// trees that read it with integers. An interval is the union of the values written to a variable, found to a
/// fixed point; in a loop, up to its step, the condition narrows it. Every value inside <c>±2^53</c> is one a
/// double holds exactly, so no float operation rounded.
/// </summary>
public static class GoFloatCounters {

  /// <summary>The bound no value of an interval reaches: from here on a double skips integers.</summary>
  private const double Limit = 9007199254740992.0;

  /// <summary>The most rounds the intervals take to settle before the variables still growing are given up.</summary>
  private const int Rounds = 16;

  /// <summary>The module with the counters of its loops made integers.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var functions = module.Functions.Select(function => new Counters(function).Lowered()).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  /// <summary>The whole numbers from one to another; none where the lowest is above the highest.</summary>
  private readonly record struct Interval(Int128 Low, Int128 High) {

    public static readonly Interval None = new(1, 0);

    public bool IsNone => this.Low > this.High;

    public bool Fits => this.IsNone || (this.Low >= int.MinValue && this.High <= int.MaxValue);

    public Interval With(Interval other) => this.IsNone ? other : other.IsNone ? this : new(Int128.Min(this.Low, other.Low), Int128.Max(this.High, other.High));

    /// <summary>What an operator makes of two intervals; <see langword="null"/> where a double may round.</summary>
    public static Interval? Of(IrBinaryOp op, Interval left, Interval right) {
      if (left.IsNone || right.IsNone)
        return None;

      if (op == IrBinaryOp.Add)
        return Exact(left.Low + right.Low, left.High + right.High);
      if (op == IrBinaryOp.Subtract)
        return Exact(left.Low - right.High, left.High - right.Low);

      Int128[] products = [left.Low * right.Low, left.Low * right.High, left.High * right.Low, left.High * right.High];
      return Exact(products.Min(), products.Max());
    }

    private static Interval? Exact(Int128 low, Int128 high) => low > -(Int128)Limit && high < (Int128)Limit ? new(low, high) : null;

  }

  /// <summary>A comparison of a variable with a bound, known to hold.</summary>
  private sealed record Guard(IrLocal Local, IrBinaryOp Op, IrExpr Bound);

  /// <summary>A value written to a variable, and what holds where it is.</summary>
  private sealed record Write(IrExpr Value, IReadOnlyList<Guard> Guards);

  /// <summary>One function. Its body is walked once to find what is written where, and once more to retype it.</summary>
  private sealed class Counters(IrFunction function) {

    /// <summary>The values written to each <c>f64</c> variable of the function.</summary>
    private readonly Dictionary<IrLocal, List<Write>> _writes = function.Locals.Where(local => local is { Type.Kind: IrTypeKind.F64, IsReference: false }).Distinct().ToDictionary(local => local, _ => new List<Write>());

    /// <summary>The variables written in a way no value stands for, or seen by a closure.</summary>
    private readonly HashSet<IrLocal> _pinned = [];

    private Dictionary<IrLocal, Interval> _intervals = [];

    private readonly Dictionary<IrLocal, IrLocal> _retyped = [];

    public IrFunction Lowered() {
      if (this._writes.Count == 0)
        return function;

      this.Block(function.Body, []);
      this.Settle();
      // The counters, and with them the variables they start from, step by and are compared with.
      var pending = new Queue<IrLocal>(this._intervals.Keys.Where(local => this._writes[local].Any(write => write.Guards.Any(guard => guard.Local == local) && Leaves(write.Value).Contains(local))));
      while (pending.TryDequeue(out var local)) {
        if (this._retyped.ContainsKey(local) || !this._intervals.TryGetValue(local, out var interval))
          continue;

        this._retyped[local] = this.Named(local.Name, interval.Fits ? IrType.I32 : IrType.I64);
        foreach (var write in this._writes[local])
          foreach (var read in write.Guards.Where(guard => guard.Local == local).Select(guard => guard.Bound).Append(write.Value).SelectMany(Leaves))
            pending.Enqueue(read);
      }

      return this._retyped.Count == 0 ? function : function with {
        Locals = [.. function.Locals.Select(local => this._retyped.GetValueOrDefault(local, local))],
        Body = this.Block(function.Body, [])
      };
    }

    /// <summary>The variables a tree of floats reads itself.</summary>
    private static IEnumerable<IrLocal> Leaves(IrExpr expression) => expression switch {
      IrLocalRef reference => [reference.Local],
      IrBinary { Type.Kind: IrTypeKind.F64 } binary => Leaves(binary.Left).Concat(Leaves(binary.Right)),
      _ => []
    };

    /// <summary>A variable of a type under a name the function has no variable of that type for.</summary>
    private IrLocal Named(string name, IrType type) {
      var taken = function.Parameters.Concat(function.Locals).Concat(this._retyped.Values).ToHashSet();
      var local = new IrLocal(name, type);
      for (var number = 2; taken.Contains(local); ++number)
        local = new IrLocal($"{name}${number}", type);
      return local;
    }

    // ---- The intervals --------------------------------------------------------------------------

    /// <summary>Finds the intervals; a variable with a value that has none, that may be <c>-0</c> or that still grows is given up, and the rest settle again.</summary>
    private void Settle() {
      var open = this._writes.Keys.Where(local => !this._pinned.Contains(local)).ToHashSet();
      while (open.Count > 0) {
        this._intervals = open.ToDictionary(local => local, _ => Interval.None);
        var leaving = new HashSet<IrLocal>();
        for (var round = 0; leaving.Count == 0; ++round) {
          var growing = new HashSet<IrLocal>();
          foreach (var local in open)
            foreach (var write in this._writes[local])
              if (this.Reached(local, write) is not { } interval || this.NegativeZero(write.Value, write.Guards)) {
                leaving.Add(local);
              } else if (this._intervals[local].With(interval) is var grown && grown != this._intervals[local]) {
                this._intervals[local] = grown;
                growing.Add(local);
              }

          if (leaving.Count == 0 && growing.Count == 0)
            return;
          if (round == Rounds)
            leaving.UnionWith(growing);
        }

        open.ExceptWith(leaving);
      }

      this._intervals = [];
    }

    /// <summary>
    /// The interval of a value written. A step that grows its variable is taken to go on up to what its guards let
    /// it: one step a round would never reach a length.
    /// </summary>
    private Interval? Reached(IrLocal local, Write write) {
      var before = this._intervals[local];
      var first = this.Of(write.Value, write.Guards);
      if (first is not { IsNone: false } next || before.IsNone)
        return first;

      this._intervals[local] = new(next.Low < before.Low ? 1 - (Int128)Limit : before.Low, next.High > before.High ? (Int128)Limit - 1 : before.High);
      // Nothing stops it: it grows by its steps until the rounds are over.
      var reached = this.Of(write.Value, write.Guards) ?? next;
      this._intervals[local] = before;
      return reached.With(next);
    }

    /// <summary>The interval of a tree of whole numbers, every partial result included; <see langword="null"/> for any other expression.</summary>
    private Interval? Of(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      IrConst { Type.Kind: IrTypeKind.F64 } constant => BitConverter.Int64BitsToDouble(constant.Value) is var value && Math.Abs(value) < Limit && Math.Truncate(value) == value ? new((Int128)value, (Int128)value) : null,
      IrConst { Type: { IsInteger: true, Bits: <= 32 } } constant => new(constant.Value, constant.Value),
      IrLocalRef { Type.Kind: IrTypeKind.F64 } reference => this._intervals.TryGetValue(reference.Local, out var interval) ? this.Guarded(reference.Local, interval, guards) : null,
      IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true, Bits: <= 32 } } operand } => this.Whole(operand, guards),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply, Type.Kind: IrTypeKind.F64 } binary
        => this.Of(binary.Left, guards) is { } left && this.Of(binary.Right, guards) is { } right ? Interval.Of(binary.Op, left, right) : null,
      { Type: { IsInteger: true, Bits: <= 32 } } => this.Whole(expression, guards),
      _ => null
    };

    /// <summary>The interval of an integer: a number, a length, a whole number converted, or any value of its type.</summary>
    private Interval Whole(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      IrConst constant => new(constant.Value, constant.Value),
      IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength } or IrCollection { Op: IrCollectionOp.ListCount } => new(0, int.MaxValue),
      IrConvert { Operand.Type.Kind: IrTypeKind.F64 } conversion when this.Held(conversion, guards) is { } held => held,
      _ => Values(expression.Type)
    };

    private static Interval Values(IrType type) => type.IsSigned ? new(-((Int128)1 << (type.Bits - 1)), ((Int128)1 << (type.Bits - 1)) - 1) : new(0, ((Int128)1 << type.Bits) - 1);

    /// <summary>The interval of a whole number converted to an integer type that holds it; <see langword="null"/> where it may not.</summary>
    private Interval? Held(IrConvert conversion, IReadOnlyList<Guard> guards)
      => this.Of(conversion.Operand, guards) is { IsNone: false } held && Values(conversion.Type).With(held) == Values(conversion.Type) ? held : null;

    /// <summary>Whether an expression with an interval does nothing and never traps.</summary>
    private bool Idle(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      IrConvert { Operand.Type.Kind: IrTypeKind.F64 } conversion => (conversion.Contract == IrConversion.Saturate || this.Held(conversion, guards) is not null) && this.Idle(conversion.Operand, guards),
      IrConvert { Type.Kind: IrTypeKind.F64 } conversion => this.Idle(conversion.Operand, guards),
      IrBinary { Type.Kind: IrTypeKind.F64 } binary => this.Idle(binary.Left, guards) && this.Idle(binary.Right, guards),
      _ => IrPurity.IsPure(expression)
    };

    /// <summary>An interval without what the comparisons known to hold leave out.</summary>
    private Interval Guarded(IrLocal local, Interval interval, IReadOnlyList<Guard> guards) {
      foreach (var guard in guards.Where(guard => guard.Local == local))
        // The bound may be any value it ever has: what holds of it here need not have held where it was compared.
        if (this.Of(guard.Bound, []) is { } bound)
          interval = bound.IsNone ? bound : guard.Op switch {
            IrBinaryOp.Less => interval with { High = Int128.Min(interval.High, bound.High - 1) },
            IrBinaryOp.LessOrEqual => interval with { High = Int128.Min(interval.High, bound.High) },
            IrBinaryOp.Greater => interval with { Low = Int128.Max(interval.Low, bound.Low + 1) },
            _ => interval with { Low = Int128.Max(interval.Low, bound.Low) }
          };

      return interval.IsNone ? Interval.None : interval;
    }

    /// <summary>Whether a tree of whole numbers may be <c>-0</c>, which no integer is; a variable with an interval never is.</summary>
    private bool NegativeZero(IrExpr expression, IReadOnlyList<Guard> guards) {
      if (expression is IrConst constant)
        return constant.Value == BitConverter.DoubleToInt64Bits(-0.0);
      if (expression is not IrBinary binary)
        return false;
      if (this.NegativeZero(binary.Left, guards) || this.NegativeZero(binary.Right, guards))
        return true;

      // Only a product of zero and a negative number is left: 0 + 0 and 0 - 0 are +0.
      return binary.Op == IrBinaryOp.Multiply && this.Of(binary.Left, guards) is { } left && this.Of(binary.Right, guards) is { } right
        && ((left.Low < 0 && right.Low <= 0 && right.High >= 0) || (right.Low < 0 && left.Low <= 0 && left.High >= 0));
    }

    // ---- What holds where -----------------------------------------------------------------------

    /// <summary>The comparisons a condition that holds is made of, of variables of the function with a bound.</summary>
    private IEnumerable<Guard> Holding(IrExpr condition) {
      if (condition is not IrBinary binary)
        return [];
      if (binary.Op == IrBinaryOp.LogicalAnd)
        return this.Holding(binary.Left).Concat(this.Holding(binary.Right));

      IrBinaryOp? turned = binary.Op switch {
        IrBinaryOp.Less => IrBinaryOp.Greater,
        IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
        IrBinaryOp.Greater => IrBinaryOp.Less,
        IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
        _ => null
      };
      if (turned is not { } other)
        return [];

      var guards = new List<Guard>();
      if (binary.Left is IrLocalRef left && this._writes.ContainsKey(left.Local))
        guards.Add(new(left.Local, binary.Op, binary.Right));
      if (binary.Right is IrLocalRef right && this._writes.ContainsKey(right.Local))
        guards.Add(new(right.Local, other, binary.Left));
      return guards;
    }

    /// <summary>The variables of the function some statements write, those of the block values in them included.</summary>
    private static IEnumerable<IrLocal> Written(IEnumerable<IrStmt> statements) => statements.SelectMany(statement => statement switch {
      IrDeclare declaration => [declaration.Local],
      IrAssign assignment => [assignment.Local],
      IrExprStmt { Expression: IrStep { Target: IrLocalRef stepped } } => [stepped.Local],
      _ => Enumerable.Empty<IrLocal>()
    }).Concat(statements.SelectMany(IrTree.Expressions).SelectMany(Written));

    private static IEnumerable<IrLocal> Written(IrExpr expression) => IrTree.Nodes(expression).OfType<IrBlockValue>().SelectMany(value => Written(IrBodies.Statements(value.Body)));

    /// <summary>What holds in a loop up to a write of the variable at its end: that of the step of a <c>for</c>, or the last statement of a <c>while</c>.</summary>
    private List<Guard> Inside(IrExpr condition, IrBlock body, IrBlock? step) {
      var written = Written(IrBodies.Statements(body)).Concat(step is null ? [] : Written(IrBodies.Statements(step))).Concat(Written(condition)).ToList();
      // Written itself, not by a statement inside a value: what stands behind that in the same statement would read the new value.
      var last = (step?.Statements ?? body.Statements.TakeLast(1)).Select(statement => statement switch {
        IrAssign assignment => assignment.Local,
        IrExprStmt { Expression: IrStep { Target: IrLocalRef stepped } } => stepped.Local,
        _ => null
      }).ToList();
      return [.. this.Holding(condition).Where(guard => written.Count(local => local == guard.Local) is var count && (count == 0 || (count == 1 && last.Contains(guard.Local))))];
    }

    // ---- The walk -------------------------------------------------------------------------------

    private IrBlock Block(IrBlock block, IReadOnlyList<Guard> guards) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        statements.Add(this.Statement(statement, guards));
        // Behind the write that ends the pass of a loop, its condition holds no longer.
        if (guards.Count > 0 && Written([statement]).ToList() is { Count: > 0 } written)
          guards = [.. guards.Where(guard => !written.Contains(guard.Local))];
      }

      return new IrBlock(statements);
    }

    private IrStmt Statement(IrStmt statement, IReadOnlyList<Guard> guards) {
      switch (statement) {
        case IrBlock block:
          return this.Block(block, guards);
        case IrDeclare { Initializer: null } declaration:
          this.Writes(declaration.Local, new IrConst(IrType.F64, 0), guards);
          return this._retyped.TryGetValue(declaration.Local, out var unset) ? new IrDeclare(unset, null) : statement;
        case IrDeclare { Initializer: { } first } declaration:
          return new IrDeclare(this._retyped.GetValueOrDefault(declaration.Local, declaration.Local), this.Value(declaration.Local, first, guards));
        case IrAssign assignment:
          return new IrAssign(this._retyped.GetValueOrDefault(assignment.Local, assignment.Local), this.Value(assignment.Local, assignment.Value, guards));
        case IrExprStmt { Expression: IrStep { Target: IrLocalRef { Local: var stepped } } step } when this._writes.ContainsKey(stepped):
          var next = this.Value(stepped, new IrBinary(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, step.Target, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(1))), guards);
          return this._retyped.TryGetValue(stepped, out var counter) ? new IrAssign(counter, next) : statement;
        case IrForEachSequence loop:
          this._pinned.Add(loop.Element);
          break;
        case IrForEachCollection loop:
          this._pinned.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrWhile loop:
          return new IrWhile(this.Expression(loop.Condition, guards), this.Block(loop.Body, [.. guards, .. this.Inside(loop.Condition, loop.Body, null)]));
        case IrFor loop:
          IReadOnlyList<Guard> inside = [.. guards, .. this.Inside(loop.Condition, loop.Body, loop.Step)];
          return loop with {
            Condition = this.Expression(loop.Condition, guards),
            Body = this.Block(loop.Body, inside),
            Step = this.Block(loop.Step, inside),
            PerIteration = [.. loop.PerIteration.Select(local => this._retyped.GetValueOrDefault(local, local))]
          };
      }

      return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => this.Expression(expression, guards))], [.. IrTree.Blocks(statement).Select(block => this.Block(block, guards))]);
    }

    /// <summary>Notes a value written to a variable of the function.</summary>
    private void Writes(IrLocal local, IrExpr value, IReadOnlyList<Guard> guards) {
      if (this._retyped.Count == 0 && this._writes.TryGetValue(local, out var writes))
        writes.Add(new(value, guards));
    }

    /// <summary>A value written to a variable, as the integer it is where the variable is one.</summary>
    private IrExpr Value(IrLocal local, IrExpr value, IReadOnlyList<Guard> guards) {
      this.Writes(local, value, guards);
      if (!this._retyped.TryGetValue(local, out var counter))
        return this.Expression(value, guards);

      var type = counter.Type == IrType.I32 ? this.Computed(value, guards) : IrType.I64;
      var whole = this.Integer(value, type, guards);
      return type == counter.Type ? whole : new IrConvert(counter.Type, whole);
    }

    private IrExpr Expression(IrExpr expression, IReadOnlyList<Guard> guards) {
      switch (expression) {
        case IrLocalRef reference when this._retyped.TryGetValue(reference.Local, out var local):
          // Where the condition keeps it inside, an i64 is the i32 IrIntegralFloats takes as a leaf.
          IrExpr held = new IrLocalRef(local) { Origins = reference.Origins };
          if (local.Type != IrType.I32 && this.Of(reference, guards) is { Fits: true })
            held = new IrConvert(IrType.I32, held);
          return new IrConvert(IrType.F64, held);
        case IrStep { Target: IrLocalRef stepped }:
          this._pinned.Add(stepped.Local);
          return expression;
        case IrBind bind:
          this._pinned.Add(bind.Local);
          break;
        case IrRef or IrIntrinsic { Op: >= IrIntrinsicOp.Pin and <= IrIntrinsicOp.PointerCast }:
          this._pinned.UnionWith(IrTree.Operands(expression).OfType<IrLocalRef>().Select(place => place.Local));
          break;
        case IrLambda lambda:
          this._pinned.UnionWith(lambda.Captures.Concat(lambda.Locals).Concat(lambda.Parameters));
          return lambda;
        case IrBlockValue value:
          return value with { Body = this.Block(value.Body, guards), Value = this.Expression(value.Value, guards) };
        case IrBinary { Op: IrBinaryOp.LogicalAnd } both:
          var written = Written(both.Right).ToList();
          return both with { Left = this.Expression(both.Left, guards), Right = this.Expression(both.Right, [.. guards, .. this.Holding(both.Left).Where(guard => !written.Contains(guard.Local))]) };
        case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when this._retyped.Count > 0 && this.Of(comparison.Left, guards) is { } left && this.Of(comparison.Right, guards) is { } right:
          if (Decided(comparison.Op, left, right) is { } answer && this.Idle(comparison.Left, guards) && this.Idle(comparison.Right, guards))
            return new IrConst(IrType.Bool, answer ? 1 : 0);
          if (comparison.Left.Type.IsInteger || !this.Reads(Leaves(comparison.Left).Concat(Leaves(comparison.Right))))
            break;

          var type = this.Computed(comparison.Left, guards) == IrType.I32 ? this.Computed(comparison.Right, guards) : IrType.I64;
          var (first, second) = (this.Integer(comparison.Left, type, guards), this.Integer(comparison.Right, type, guards));
          // trunc(i) == i, as an index is asked for being a whole number.
          return first.Equals(second) && this.Idle(comparison.Left, guards)
            ? new IrConst(IrType.Bool, comparison.Op is IrBinaryOp.Equal or IrBinaryOp.LessOrEqual or IrBinaryOp.GreaterOrEqual ? 1 : 0)
            : comparison with { Left = first, Right = second };
        case IrConvert { Type: { IsInteger: true, Bits: <= 32 }, Operand: { Type.Kind: IrTypeKind.F64 } operand } conversion when this.Reads(Leaves(operand)) && this.Of(operand, guards) is not null:
          var inside = this.Held(conversion, guards) is not null;
          // A saturation of a number the type does not hold stays a float's.
          if (inside || conversion.Contract != IrConversion.Saturate)
            return this.Converted(operand, conversion.Type, inside ? IrConversion.Wrap : conversion.Contract, guards);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } operand] } when this.Reads(Leaves(operand)) && this.Of(operand, guards) is not null:
          return this.Converted(operand, expression.Type, IrConversion.Wrap, guards);
      }

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(operand => this.Expression(operand, guards))]);
    }

    /// <summary>Whether a tree reads integers that were floats, and no other variable.</summary>
    private bool Reads(IEnumerable<IrLocal> leaves) => leaves.ToList() is { Count: > 0 } read && read.All(this._retyped.ContainsKey);

    /// <summary>A tree of whole numbers converted to an integer type.</summary>
    private IrExpr Converted(IrExpr tree, IrType type, IrConversion contract, IReadOnlyList<Guard> guards) {
      var whole = this.Integer(tree, this.Computed(tree, guards), guards);
      return whole.Type == type ? whole : new IrConvert(type, whole, contract);
    }

    /// <summary>The answer of a comparison the intervals of its sides decide; <see langword="null"/> where they do not.</summary>
    private static bool? Decided(IrBinaryOp op, Interval left, Interval right) {
      if (left.IsNone || right.IsNone)
        return null;

      return op switch {
        IrBinaryOp.Less => left.High < right.Low ? true : left.Low >= right.High ? false : null,
        IrBinaryOp.LessOrEqual => left.High <= right.Low ? true : left.Low > right.High ? false : null,
        IrBinaryOp.Greater => Decided(IrBinaryOp.Less, right, left),
        IrBinaryOp.GreaterOrEqual => Decided(IrBinaryOp.LessOrEqual, right, left),
        _ => left.High < right.Low || right.High < left.Low ? op == IrBinaryOp.NotEqual : null
      };
    }

    /// <summary>The integer type that holds a tree of whole numbers, every partial result included.</summary>
    private IrType Computed(IrExpr expression, IReadOnlyList<Guard> guards)
      => this.Of(expression, guards) is { Fits: true } && (expression is not IrBinary binary || (this.Computed(binary.Left, guards) == IrType.I32 && this.Computed(binary.Right, guards) == IrType.I32)) ? IrType.I32 : IrType.I64;

    /// <summary>A tree of whole numbers as the same operations on integers of a type.</summary>
    private IrExpr Integer(IrExpr expression, IrType type, IReadOnlyList<Guard> guards) {
      IrExpr Typed(IrExpr value) => value.Type == type ? value : new IrConvert(type, value);
      return expression switch {
        IrConst constant => new IrConst(type, (long)BitConverter.Int64BitsToDouble(constant.Value)),
        IrConvert conversion => Typed(this.Expression(conversion.Operand, guards)),
        IrLocalRef reference => Typed(new IrLocalRef(this._retyped[reference.Local]) { Origins = reference.Origins }),
        _ => new IrBinary(((IrBinary)expression).Op, this.Integer(((IrBinary)expression).Left, type, guards), this.Integer(((IrBinary)expression).Right, type, guards)) { Origins = expression.Origins }
      };
    }

  }

}
