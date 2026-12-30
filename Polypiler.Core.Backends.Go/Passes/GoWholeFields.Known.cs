using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

// What is known of the places of a function at one point of it.
public static partial class GoWholeFields {

  /// <summary>The whole numbers from one to another; none where the lowest is above the highest.</summary>
  private readonly record struct Interval(Int128 Low, Int128 High) {

    public static readonly Interval None = new(1, 0);

    public bool IsNone => this.Low > this.High;

    /// <summary>The smallest type for it.</summary>
    public IrType Type => this.IsIn(IrType.I32) ? IrType.I32 : IrType.I64;

    public static Interval Of(Int128 number) => new(number, number);

    /// <summary>All values of an integer type; <see langword="null"/> for any other type, and for one with values a double skips.</summary>
    public static Interval? Of(IrType type) => type is not { IsInteger: true, IsBigInt: false, Bits: <= 32 } ? null
      : type.IsSigned ? new(-((Int128)1 << (type.Bits - 1)), ((Int128)1 << (type.Bits - 1)) - 1) : new(0, ((Int128)1 << type.Bits) - 1);

    public bool IsIn(IrType type) => this.IsNone || (Of(type) is { } all && this.Low >= all.Low && this.High <= all.High);

    public Interval With(Interval other) => this.IsNone ? other : other.IsNone ? this : new(Int128.Min(this.Low, other.Low), Int128.Max(this.High, other.High));

    /// <summary>What is left of it from one number to another.</summary>
    public Interval Within(Int128 low, Int128 high) => new Interval(Int128.Max(this.Low, low), Int128.Min(this.High, high)) is { IsNone: false } inside ? inside : None;

    /// <summary>What an operator makes of two intervals; <see langword="null"/> where a double may round, trap or give <c>-0</c>.</summary>
    public static Interval? Of(IrBinaryOp op, Interval left, Interval right) {
      if (left.IsNone || right.IsNone)
        return None;

      switch (op) {
        case IrBinaryOp.Add:
          return new(left.Low + right.Low, left.High + right.High);
        case IrBinaryOp.Subtract:
          return new(left.Low - right.High, left.High - right.Low);
        case IrBinaryOp.Remainder when left.Low >= 0 && right.Low > 0:
          return new(0, Int128.Min(left.High, right.High - 1));
        case IrBinaryOp.Multiply when left.Low >= 0 && right.Low >= 0:
          return new(left.Low * right.Low, left.High * right.High);
        default:
          return null;
      }
    }

  }

  /// <summary>A variable, or a field of the object a variable holds.</summary>
  private sealed record Place(IrLocal Local, IrField? Field = null) {

    public bool Equals(Place? other) => other is not null && this.Local == other.Local && ReferenceEquals(this.Field, other.Field);

    public override int GetHashCode() => HashCode.Combine(this.Local, this.Field?.Name);

  }

  /// <summary>Two places, or one, and a number.</summary>
  private sealed record Sum(Place? First, Place? Second, Int128 By);

  /// <summary>A comparison that holds: a place, or the sum of two, is at most another place and a number.</summary>
  private sealed record AtMost(Place First, Place? Second, Place Bound, Int128 By) {

    public bool Names(Func<Place, bool> which) => which(this.First) || which(this.Bound) || (this.Second is { } second && which(second));

    public bool IsOf(Place first, Place? second) => (this.First == first && this.Second == second) || (this.First == second && this.Second == first);

  }

  /// <summary>What is known at one point: the numbers a place holds there, the comparisons, and the places a variable was given the value of.</summary>
  private sealed class Known {

    private readonly Dictionary<Place, Interval> _numbers;
    private readonly Dictionary<Place, Place> _same;
    private readonly HashSet<AtMost> _most;

    /// <summary>What the statement looked at writes while it is evaluated: a read of it may be from before or behind.</summary>
    private Func<Place, bool>? _moving;

    /// <summary>What expressions were found to be while nothing changed here: the parts of a deep one are asked for at every level.</summary>
    private readonly Dictionary<IrExpr, Interval?> _values = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<IrExpr, Sum?> _sums = new(ReferenceEqualityComparer.Instance);

    public Known() => (this._numbers, this._same, this._most) = ([], [], []);

    private Known(Known other) {
      (this._numbers, this._same, this._most) = (new(other._numbers), new(other._same), [.. other._most]);
      this._moving = other._moving;
    }

    public Known Copy() => new(this);

    public Interval? Value(IrExpr expression, Func<Interval?> find) {
      if (!this._values.TryGetValue(expression, out var value))
        this._values[expression] = value = find();
      return value;
    }

    public Sum? Sum(IrExpr expression, Func<Sum?> find) {
      if (!this._sums.TryGetValue(expression, out var sum))
        this._sums[expression] = sum = find();
      return sum;
    }

    private void Changed() {
      this._values.Clear();
      this._sums.Clear();
    }

    /// <summary>Whether a place has another value within the statement looked at.</summary>
    public bool IsMoving(Place place) => this._moving?.Invoke(place) == true;

    /// <summary>Begins a statement that writes some places while it is evaluated, or ends it.</summary>
    public void Moving(Func<Place, bool>? which) {
      this._moving = which;
      this.Changed();
    }

    public Interval? Number(Place place) => this._numbers.TryGetValue(place, out var number) ? number : null;

    /// <summary>The place a variable has its value from, as long as neither changed.</summary>
    public Place Root(Place place) => this._same.GetValueOrDefault(place, place);

    public IEnumerable<AtMost> Most => this._most;

    public void Set(Place place, Interval number) {
      this._numbers[place] = number;
      this.Changed();
    }

    public void Same(Place place, Place root) {
      this._same[place] = this.Root(root);
      this.Changed();
    }

    public void Add(AtMost comparison) {
      this._most.Add(comparison with {
        First = this.Root(comparison.First),
        Second = comparison.Second is { } second ? this.Root(second) : null,
        Bound = this.Root(comparison.Bound)
      });
      this.Changed();
    }

    /// <summary>Forgets the places that may have another value now.</summary>
    public void Forget(Func<Place, bool> which) {
      foreach (var place in this._numbers.Keys.Where(which).ToList())
        this._numbers.Remove(place);
      foreach (var (place, root) in this._same.Where(pair => which(pair.Key) || which(pair.Value)).ToList())
        this._same.Remove(place);
      this._most.RemoveWhere(comparison => comparison.Names(which));
      this.Changed();
    }

    /// <summary>What holds of a place that went up by one number at least and another at most.</summary>
    public void Move(Place place, Interval by) {
      var moved = this._most.Where(comparison => comparison.Names(place.Equals)).ToList();
      this.Forget(place.Equals);
      foreach (var comparison in moved) {
        var up = (comparison.First == place ? 1 : 0) + (comparison.Second == place ? 1 : 0);
        this._most.Add(comparison with { By = comparison.By + (up * by.High) - (comparison.Bound == place ? by.Low : 0) });
      }
    }

    /// <summary>What holds on both of two ways to one point.</summary>
    public Known With(Known other) {
      var both = new Known();
      foreach (var (place, number) in this._numbers)
        if (other._numbers.TryGetValue(place, out var second))
          both._numbers.Add(place, number.With(second));
      foreach (var (place, root) in this._same)
        if (other._same.TryGetValue(place, out var second) && second == root)
          both._same.Add(place, root);
      both._most.UnionWith(this._most.Where(other._most.Contains));
      return both;
    }

  }

}
