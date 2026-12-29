using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

// The walk through a function: what holds where, what is written to the fields and the variables, and the integers in their place.
public static partial class GoWholeFields {

  /// <summary>How many comparisons a sum is followed through.</summary>
  private const int Depth = 3;

  /// <summary>One function.</summary>
  /// <param name="fields">The fields of the module.</param>
  /// <param name="function">The function.</param>
  /// <param name="made">The class the function makes an object of, whose fields it finds empty; <see langword="null"/> for any other function.</param>
  private sealed partial class Body(Fields fields, IrFunction function, IrClassType? made) {

    /// <summary>The variables a closure sees or a reference is made to, of which nothing is known.</summary>
    private readonly HashSet<IrLocal> _open = [.. IrTree.Nodes(function.Body).SelectMany(node => node switch {
      IrLambda lambda => lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals),
      IrRef { Place: IrLocalRef place } => [place.Local],
      _ => Enumerable.Empty<IrLocal>()
    })];

    private readonly Dictionary<IrLocal, Held> _held = [];

    /// <summary>The variables that never change once they have a value: a field of the object one holds stays the same place.</summary>
    private readonly HashSet<IrLocal> _changed = [.. AllStatements(function.Body).OfType<IrAssign>().Select(assignment => assignment.Local)];

    private readonly Dictionary<IrLocal, IrLocal> _retyped = [];

    public IReadOnlyList<IrLocal> Parameters => function.Parameters;

    /// <summary>What the function gives where that is all it does; <see langword="null"/> for any other function.</summary>
    public IrExpr? Result => function.Body.Statements is [IrReturn { Value: { } value }] ? value : null;

    /// <summary>What the numbers of its own object hold where the function ends.</summary>
    private readonly Dictionary<IrField, Held> _left = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether the function has ended when its call has.</summary>
    public bool IsPlain { get; } = !AllStatements(function.Body).Any(statement => statement is IrYield or IrYieldFrom or IrYieldBreak) && !IrTree.Nodes(function.Body).Any(node => node is IrAwait);

    /// <summary>The numbers of the variables, and of the fields where it ends.</summary>
    public IEnumerable<Held> Variables => this._held.Values.Concat(this._left.Values);

    /// <summary>The fields <see cref="Left"/> knows.</summary>
    public IEnumerable<IrField> Ended => this._left.Keys;

    /// <summary>What a field of its object holds where the function ends, if it writes any.</summary>
    public Interval? Left(IrField field) => this._left.TryGetValue(field, out var held) ? held.Interval : null;

    /// <summary>Whether something new was found on this walk.</summary>
    private bool _grew;

    /// <summary>Whether the walk writes the integers.</summary>
    private bool _writes;

    /// <summary>Whether the function is the step of a field, whose calls say what it writes.</summary>
    private readonly bool _isStep = fields.IsStep(function.Name);

    /// <summary>Whether a statement of the function gives a field another value.</summary>
    public bool Writes(Func<IrField, bool> which)
      => AllStatements(function.Body).OfType<IrFieldStore>().Any(store => which(store.Field)) || IrTree.Nodes(function.Body).Select(fields.StepOf).Any(step => step?.Target is IrFieldLoad load && which(load.Field));

    /// <summary>Walks through the function once.</summary>
    /// <returns>Whether that showed any more than the last time.</returns>
    public bool Settle() {
      this._grew = false;
      this.Whole();
      return this._grew;
    }

    /// <summary>Chooses the variables that become integers: those a field that does is written from or read into, and in turn what these are written from or compared with.</summary>
    public void Choose() {
      var trees = new List<(IrLocal? Of, IrExpr Tree)>();
      foreach (var statement in AllStatements(function.Body))
        switch (statement) {
          case IrFieldStore store when fields.Now(store.Field) != store.Field:
            trees.Add((null, store.Value));
            break;
          case IrDeclare { Initializer: { } value } declaration:
            trees.Add((declaration.Local, value));
            break;
          case IrAssign assignment:
            trees.Add((assignment.Local, assignment.Value));
            break;
        }

      var compared = IrTree.Nodes(function.Body).OfType<IrBinary>().Where(binary => IsOrder(binary.Op)).ToList();
      var pending = new Queue<IrLocal>(trees.SelectMany(tree => tree.Of is null ? Leaves(tree.Tree) : this.IsInteger(tree.Tree) ? [tree.Of] : []));
      while (pending.TryDequeue(out var local)) {
        if (this._retyped.ContainsKey(local) || local.Type.Kind != IrTypeKind.F64 || !this._held.TryGetValue(local, out var held) || held.Interval is not { } interval)
          continue;

        this._retyped.Add(local, this.Named(local.Name, interval.Type));
        // What it is made of, what is made of it, and the counters it bounds.
        foreach (var other in trees.Where(tree => tree.Of == local).SelectMany(tree => Leaves(tree.Tree))
          .Concat(trees.Where(tree => tree.Of is { } made && made != local && Leaves(tree.Tree).Contains(local)).Select(tree => tree.Of!))
          .Concat(compared.Where(binary => binary.Right is IrLocalRef right && right.Local == local).Select(binary => binary.Left).OfType<IrLocalRef>().Select(left => left.Local)))
          pending.Enqueue(other);
      }
    }

    /// <summary>The function with its integers.</summary>
    public IrFunction Lowered() {
      if (this._retyped.Count == 0 && !IrTree.Nodes(function.Body).OfType<IrFieldLoad>().Select(load => load.Field).Concat(AllStatements(function.Body).OfType<IrFieldStore>().Select(store => store.Field)).Any(field => fields.Now(field) != field))
        return function;

      this._writes = true;
      return function with { Locals = [.. function.Locals.Select(this.Now)], Body = this.Whole() };
    }

    /// <summary>A variable of a type under a name the function has no variable of that type for.</summary>
    private IrLocal Named(string name, IrType type) {
      var taken = function.Parameters.Concat(function.Locals).Concat(this._retyped.Values).ToHashSet();
      var local = new IrLocal(name, type);
      for (var number = 2; taken.Contains(local); ++number)
        local = new IrLocal($"{name}${number}", type);
      return local;
    }

    private IrLocal Now(IrLocal local) => this._retyped.GetValueOrDefault(local, local);

    private static bool IsOrder(IrBinaryOp op) => op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual;

    /// <summary>The variables a number is computed from itself.</summary>
    private static IEnumerable<IrLocal> Leaves(IrExpr expression) => expression switch {
      IrLocalRef reference => [reference.Local],
      IrBinary or IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max } => IrTree.Operands(expression).SelectMany(Leaves),
      IrConditional choice => Leaves(choice.WhenTrue).Concat(Leaves(choice.WhenFalse)),
      _ => []
    };

    private IrBlock Whole() {
      var known = new Known();
      if (made is not null)
        foreach (var field in made.Fields)
          known.Set(new(function.Parameters[0], field), Interval.Of(0));
      var (block, end) = this.Block(function.Body, known);
      this.Ends(end);
      return block;
    }

    /// <summary>Takes down what the fields of the object hold at one end of the function.</summary>
    private void Ends(Known? known) {
      if (this._writes || known is null || function.Parameters is not [{ Type.ClassType: { } type } self, ..] || this._changed.Contains(self))
        return;

      foreach (var field in type.Fields.Where(field => IsNumber(field.Type))) {
        if (!this._left.TryGetValue(field, out var held))
          this._left.Add(field, held = new(Interval.None));
        this._grew |= held.With(this.Of(new Place(self, field), known));
      }
    }

    // ---- What an expression is ------------------------------------------------------------------

    /// <summary>The place an expression reads; <see langword="null"/> for one that reads none, or one of an object that may change.</summary>
    private Place? PlaceOf(IrExpr expression) => expression switch {
      IrLocalRef reference when IsNumber(reference.Type) && !this._open.Contains(reference.Local) => new(reference.Local),
      IrFieldLoad { Target: IrLocalRef target } load when IsNumber(load.Type) && !this._changed.Contains(target.Local) => new(target.Local, load.Field),
      _ => null
    };

    /// <summary>The whole numbers a place may hold; <see langword="null"/> where one may be none.</summary>
    private Interval? Of(Place place, Known known)
      => known.Number(place) ?? (place.Field is { } field ? fields.Of(field) : this._held.TryGetValue(place.Local, out var held) ? held.Interval : function.Parameters.Contains(place.Local) ? Interval.Of(place.Local.Type) : Interval.None);

    /// <summary>The whole numbers an expression may be; <see langword="null"/> where it may be none, or <c>-0</c>.</summary>
    public Interval? Of(IrExpr expression, Known known) => known.Value(expression, () => this.Found(expression, known));

    private Interval? Found(IrExpr expression, Known known) {
      if (expression.Type.Kind != IrTypeKind.F64)
        return IsNumber(expression.Type) ? this.Integer(expression, known) is { } value && value.IsIn(expression.Type) ? value : Interval.Of(expression.Type) : null;

      var number = expression switch {
        IrConst constant => Whole(constant.Value),
        IrConstRef { Constant.Values: [var bits] } => Whole(bits),
        IrGlobalRef reference => fields.Of(reference.Global),
        IrConvert conversion => IsNumber(conversion.Operand.Type) ? this.Of(conversion.Operand, known) : null,
        // Below 2^52 no quotient is rounded up to the next whole number.
        IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Truncate, Arguments: [IrBinary { Op: IrBinaryOp.Divide } quotient] }
          => this.Of(quotient.Left, known) is { Low: var low, High: var high } && this.Of(quotient.Right, known) is { Low: var least, High: var most } && low >= 0 && low <= high && high < _limit / 2 && least > 0 && least <= most ? new(low / most, high / least) : null,
        IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate, Arguments: [var rounded] } => this.Of(rounded, known),
        _ => this.Made(expression, known)
      };
      return number is { } all && all.Low > -_limit && all.High < _limit ? all : null;

      static Interval? Whole(long bits) => BitConverter.Int64BitsToDouble(bits) is var value && Math.Abs(value) < (double)_limit && Math.Truncate(value) == value && !(value == 0 && double.IsNegative(value)) ? Interval.Of((Int128)value) : null;
    }

    /// <summary>What an integer is, before it is cut to its type.</summary>
    private Interval? Integer(IrExpr expression, Known known) => expression switch {
      IrConst constant => Interval.Of(constant.Value),
      IrConstRef { Constant.Values: [var value] } => Interval.Of(value),
      IrGlobalRef reference => fields.Of(reference.Global),
      IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength } or IrCollection { Op: IrCollectionOp.ListCount } => new(0, int.MaxValue),
      IrConvert conversion => IsNumber(conversion.Operand.Type) ? this.Of(conversion.Operand, known) : null,
      IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [var cut] } => this.Of(cut, known),
      // The bits one side leaves of the other: x & 255.
      IrBinary { Op: IrBinaryOp.And } bits => (this.Of(bits.Left, known), this.Of(bits.Right, known)) switch {
        ( { IsNone: true }, _) or (_, { IsNone: true }) => Interval.None,
        ( { Low: var one, High: var first }, { Low: var other, High: var second }) when one >= 0 || other >= 0 => new(0, one < 0 ? second : other < 0 ? first : Int128.Min(first, second)),
        _ => null
      },
      _ => this.Made(expression, known)
    };

    /// <summary>What a place, an operator, a minimum or a choice is.</summary>
    private Interval? Made(IrExpr expression, Known known) {
      switch (expression) {
        case IrFieldLoad load when this.PlaceOf(load) is null:
          return fields.Of(load.Field);
        case IrLocalRef or IrFieldLoad:
          return this.PlaceOf(expression) is { } place ? this.Of(place, known) : null;
        case IrStep step:
          return this.PlaceOf(step.Target) is { } stepped ? this.Of(stepped, known) : null;
        case IrCall when fields.StepOf(expression) is { } step:
          return this.Of(step, known);
        case IrCall call:
          return fields.Of(call, argument => this.Of(argument, known));
        case IrBind bind:
          return this.Of(bind.Value, known);
        case IrConditional choice:
          return this.Of(choice.WhenTrue, this.If(choice.Condition, true, known)) is { } yes && this.Of(choice.WhenFalse, this.If(choice.Condition, false, known)) is { } no ? yes.With(no) : null;
        case IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var second] } chosen:
          return this.Of(first, known) is not { } one || this.Of(second, known) is not { } other ? null
            : one.IsNone || other.IsNone ? Interval.None
            : chosen.Op == IrIntrinsicOp.Min ? new(Int128.Min(one.Low, other.Low), Int128.Min(one.High, other.High)) : new(Int128.Max(one.Low, other.Low), Int128.Max(one.High, other.High));
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Remainder } binary:
          if (this.Of(binary.Left, known) is not { } left || this.Of(binary.Right, known) is not { } right || Interval.Of(binary.Op, left, right) is not { } all)
            return null;

          // What is compared bounds a sum from above, and a difference from below.
          if (binary.Op == IrBinaryOp.Add && this.SumOf(binary, known) is { First: { } a } sum)
            all = all.Within(all.Low, this.Bounds(a, sum.Second, known).Where(bound => bound.Place is null).Select(bound => bound.By + sum.By).Append(all.High).Min());
          if (binary.Op == IrBinaryOp.Subtract && this.SumOf(binary.Left, known) is { First: { } from, Second: null } top && this.SumOf(binary.Right, known) is { First: { } taken, Second: null } less)
            all = all.Within(this.Bounds(taken, null, known).Where(bound => bound.Place == known.Root(from)).Select(bound => top.By - less.By - bound.By).Append(all.Low).Max(), all.High);
          return all;
        default:
          return null;
      }
    }

    /// <summary>An expression as the sum of two places at most and a number; <see langword="null"/> for any other expression, and where a part may be none.</summary>
    private Sum? SumOf(IrExpr expression, Known known) => known.Sum(expression, () => this.Added(expression, known));

    private Sum? Added(IrExpr expression, Known known) {
      if (this.PlaceOf(expression) is { } place)
        return known.IsMoving(place) || this.Of(place, known) is null ? null : new(place, null, 0);

      switch (expression) {
        case IrConvert conversion when IsNumber(conversion.Type) && IsNumber(conversion.Operand.Type) && this.Of(conversion.Operand, known) is { } kept && (conversion.Type.Kind == IrTypeKind.F64 || kept.IsIn(conversion.Type)):
          return this.SumOf(conversion.Operand, known);
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [var cut] } when this.Of(cut, known) is { } whole && whole.IsIn(expression.Type):
          return this.SumOf(cut, known);
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } binary when IsNumber(binary.Type) && this.IsExact(binary, known):
          if (this.SumOf(binary.Left, known) is not { } left || this.SumOf(binary.Right, known) is not { } right)
            return null;
          if (binary.Op == IrBinaryOp.Subtract)
            return right.First is null ? left with { By = left.By - right.By } : null;

          Place[] all = [.. new[] { left.First, left.Second, right.First, right.Second }.OfType<Place>()];
          return all.Length > 2 ? null : new(all.ElementAtOrDefault(0), all.ElementAtOrDefault(1), left.By + right.By);
        case IrConst or IrConstRef or IrGlobalRef when this.Of(expression, known) is { IsNone: false } number && number.Low == number.High:
          return new(null, null, number.Low);
        default:
          return null;
      }
    }

    /// <summary>Whether an operator of integers never leaves its type; a float that is a whole number is one no operation rounded.</summary>
    private bool IsExact(IrBinary binary, Known known)
      => this.Of(binary.Left, known) is { } left && this.Of(binary.Right, known) is { } right && Interval.Of(binary.Op, left, right) is { } all
        && (binary.Type.Kind == IrTypeKind.F64 ? all.IsNone || (all.Low > -_limit && all.High < _limit) : all.IsIn(binary.Type));

    /// <summary>The bounds of a place or the sum of two: another place and a number, or a number alone.</summary>
    private IEnumerable<(Place? Place, Int128 By)> Bounds(Place first, Place? second, Known known, int depth = Depth) {
      (first, second) = (known.Root(first), second is null ? null : known.Root(second));
      if (this.Of(first, known) is { } one && (second is null ? Interval.Of(0) : this.Of(second, known)) is { } other)
        yield return (null, one.IsNone || other.IsNone ? -_limit : one.High + other.High);
      if (second is null)
        yield return (first, 0);
      if (depth == 0)
        yield break;

      foreach (var comparison in known.Most.Concat(this.Always(first)).Concat(second is null ? [] : this.Always(second)))
        if (comparison.IsOf(first, second)) {
          foreach (var (place, by) in this.Bounds(comparison.Bound, null, known, depth - 1))
            yield return (place, by + comparison.By);
        } else if (second is not null && comparison.Second is null && (comparison.First == first || comparison.First == second)) {
          foreach (var (place, by) in this.Bounds(comparison.Bound, comparison.First == first ? second : first, known, depth - 1))
            yield return (place, by + comparison.By);
        }
    }

    /// <summary>What holds of a field of every object at every time.</summary>
    private IEnumerable<AtMost> Always(Place place) => place.Field is { } field ? fields.Bounds(field).Select(bound => new AtMost(place, null, place with { Field = bound }, 0)) : [];

    /// <summary>Whether an expression is never above a place.</summary>
    private bool IsAtMost(IrExpr expression, Place bound, Known known) => expression switch {
      IrIntrinsic { Op: IrIntrinsicOp.Min } chosen => chosen.Arguments.Any(argument => this.IsAtMost(argument, bound, known)),
      IrConditional choice => this.IsAtMost(choice.WhenTrue, bound, this.If(choice.Condition, true, known)) && this.IsAtMost(choice.WhenFalse, bound, this.If(choice.Condition, false, known)),
      _ => (this.Of(expression, known) is { } value && this.Of(bound, known) is { } least && (value.IsNone || least.IsNone || value.High <= least.Low))
        || (this.SumOf(expression, known) is { First: { } first } sum && this.Bounds(first, sum.Second, known).Any(limit => limit.Place == known.Root(bound) && limit.By + sum.By <= 0))
    };

    // ---- What holds where -----------------------------------------------------------------------

    /// <summary>What is known where a condition holds, or where it does not.</summary>
    private Known If(IrExpr condition, bool holds, Known known) {
      switch (condition) {
        case IrUnary { Op: IrUnaryOp.LogicalNot } not:
          return this.If(not.Operand, !holds, known);
        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } both when both.Op == IrBinaryOp.LogicalAnd == holds:
          return this.If(both.Right, holds, this.If(both.Left, holds, known));
        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } either:
          return this.If(either.Left, holds, known).With(this.If(either.Right, holds, this.If(either.Left, !holds, known)));
        case IrBinary binary when this.Of(binary.Left, known) is not null && this.Of(binary.Right, known) is not null:
          known = known.Copy();
          // Whole numbers have an order: what is not less is at least as large.
          switch ((binary.Op, holds)) {
            case (IrBinaryOp.Less, true) or (IrBinaryOp.GreaterOrEqual, false):
              this.Compare(binary.Left, binary.Right, -1, known);
              break;
            case (IrBinaryOp.LessOrEqual, true) or (IrBinaryOp.Greater, false):
              this.Compare(binary.Left, binary.Right, 0, known);
              break;
            case (IrBinaryOp.Greater, true) or (IrBinaryOp.LessOrEqual, false):
              this.Compare(binary.Right, binary.Left, -1, known);
              break;
            case (IrBinaryOp.GreaterOrEqual, true) or (IrBinaryOp.Less, false):
              this.Compare(binary.Right, binary.Left, 0, known);
              break;
            case (IrBinaryOp.Equal, true) or (IrBinaryOp.NotEqual, false):
              this.Compare(binary.Left, binary.Right, 0, known);
              this.Compare(binary.Right, binary.Left, 0, known);
              break;
            case (IrBinaryOp.NotEqual, true) or (IrBinaryOp.Equal, false):
              // The number at an end of what a place holds is not among it.
              if (this.PlaceOf(binary.Left) is { } place && !known.IsMoving(place) && this.Of(place, known) is { IsNone: false } held && this.Of(binary.Right, known) is { } other && other.Low == other.High)
                known.Set(place, held.Within(held.Low + (held.Low == other.Low ? 1 : 0), held.High - (held.High == other.Low ? 1 : 0)));
              // What is never above a place, and is not that place, is below it.
              if (this.SumOf(binary.Right, known) is { First: { } most, Second: null, By: var above } && above == 0 && this.IsAtMost(binary.Left, most, known))
                this.Compare(binary.Left, binary.Right, -1, known);
              if (this.SumOf(binary.Left, known) is { First: { } least, Second: null, By: var over } && over == 0 && this.IsAtMost(binary.Right, least, known))
                this.Compare(binary.Right, binary.Left, -1, known);
              break;
          }

          return known;
        default:
          return known;
      }
    }

    /// <summary>Takes down that an expression is at most another one and a number.</summary>
    private void Compare(IrExpr small, IrExpr large, Int128 by, Known known) {
      if (this.Of(small, known) is not { IsNone: false } low || this.Of(large, known) is not { IsNone: false } high)
        return;

      var (left, right) = (this.SumOf(small, known), this.SumOf(large, known));
      if (left is { First: { } first, Second: null } && this.Of(first, known) is { } smaller)
        known.Set(first, smaller.Within(smaller.Low, high.High + by - left.By));
      if (right is { First: { } bound, Second: null }) {
        if (this.Of(bound, known) is { } larger)
          known.Set(bound, larger.Within(low.Low - by - right.By, larger.High));
        if (left is { First: { } place })
          known.Add(new(place, left.Second, bound, right.By + by - left.By));
      }
    }

    /// <summary>Takes down what a place was given: how it compares with what the value is made of.</summary>
    private void Given(Place place, IrExpr value, Known known) {
      switch (value) {
        case IrIntrinsic { Op: IrIntrinsicOp.Min } least:
          foreach (var argument in least.Arguments)
            this.Below(place, argument, known);
          break;
        default:
          this.Below(place, value, known);
          if (this.SumOf(value, known) is { First: { } from, Second: null } sum) {
            known.Add(new(from, null, place, -sum.By));
            if (sum.By == 0)
              known.Same(place, from);
          }

          break;
      }
    }

    /// <summary>Takes down that a place is at most what an expression is: a sum, or the difference of two places.</summary>
    private void Below(Place place, IrExpr expression, Known known) {
      while (expression is IrConvert { Operand: IrBinary inner } conversion && this.Of(inner, known) is { } kept && (conversion.Type.Kind == IrTypeKind.F64 || kept.IsIn(conversion.Type)))
        expression = inner;

      if (this.SumOf(expression, known) is { First: { } bound, Second: null } sum)
        known.Add(new(place, null, bound, sum.By));
      else if (expression is IrBinary { Op: IrBinaryOp.Subtract } difference && this.IsExact(difference, known) && this.SumOf(difference.Left, known) is { First: { } from, Second: null } top && this.SumOf(difference.Right, known) is { First: { } taken, Second: null } less)
        known.Add(new(place, taken, from, top.By - less.By));
    }

  }

}
