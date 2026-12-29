using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.IR;
using State = System.Collections.Immutable.ImmutableDictionary<Polypiler.Core.IR.IrLocal, Polypiler.Core.Optimize.Target.FloatCounters.Interval>;

namespace Polypiler.Core.Optimize.Target;

/// <summary>
/// How often a loop runs (#3951): <c>while (left &gt; 16) { …; p += 16; left -= 16; }</c> says nothing of <c>p</c>, but each
/// pass takes 16 from <c>left</c>, which stays above 16, so there are few enough of them to bound <c>p</c>. A state knows
/// beside the values of a variable what the pass at hand has added to it, as a variable of its own.
/// </summary>
public static partial class FloatCounters {

  /// <summary>The most passes that are counted; an interval of exact numbers times as many is far from the ends of its type.</summary>
  private static readonly Int128 _mostPasses = Int128.One << 64;

  private sealed partial class Walk {

    /// <summary>For each loop around, the inner ones last: the variables it steps, each with the one that holds what a pass has added to it.</summary>
    private readonly List<IReadOnlyDictionary<IrLocal, IrLocal>> _loops = [];

    private readonly Dictionary<IrBlock, IReadOnlyDictionary<IrLocal, IrLocal>> _gains = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables a loop steps. Each loop has names of its own, and none of the source has a space.</summary>
    private IReadOnlyDictionary<IrLocal, IrLocal> GainsOf(IReadOnlyList<IrBlock> blocks) {
      if (!this._gains.TryGetValue(blocks[0], out var gains))
        this._gains.Add(blocks[0], gains = uses.Written(blocks).Distinct().Where(local => uses.Stepped.Contains(local) && !uses.Placed.Contains(local)).ToDictionary(local => local, local => new IrLocal($"{local.Name} {this._gains.Count}", IrType.I64)));
      return gains;
    }

    /// <summary>A state that knows nothing of some variables, nor of what a pass has added to them.</summary>
    private State? Without(State? state, IEnumerable<IrLocal> locals) {
      if (state is null)
        return null;

      var forgotten = locals.ToHashSet();
      return state.RemoveRange(forgotten.Concat(this._loops.SelectMany(loop => loop.Where(pair => forgotten.Contains(pair.Key)).Select(pair => pair.Value))));
    }

    /// <summary>Adds to what the passes at hand have added to a variable; <see langword="null"/> for a value that has nothing to do with the old one.</summary>
    private void Gained(IrLocal local, Interval? gain) {
      foreach (var loop in this._loops)
        if (loop.TryGetValue(local, out var gained))
          this._state = gain is { } more && this._state!.TryGetValue(gained, out var before) && (before + more) is { IsExact: true } sum ? this._state.SetItem(gained, sum) : this._state!.Remove(gained);
    }

    /// <summary>What an expression adds to a variable, where it is that variable and a sum that is neither rounded nor wrapped; <see langword="null"/> for any other.</summary>
    private Interval? Gain(IrLocal local, IrExpr expression) {
      if (this._state is null || Writes(expression) || !this._loops.Any(loop => loop.ContainsKey(local)))
        return null;

      // The conversions inside were passed when the value was visited.
      var asks = this._asks;
      this._asks = true;
      var gain = this.Added(local, expression);
      this._asks = asks;
      return gain;
    }

    private Interval? Added(IrLocal local, IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference:
          return reference.Local == local ? new Interval(0, 0) : null;
        case IrConvert { Operand: var operand }:
          return this.Values(operand) is { } values && Holds(expression.Type, values) ? this.Added(local, operand) : null;
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [var argument] }:
          return this.Values(argument) is { } number && Holds(expression.Type, number) ? this.Added(local, argument) : null;
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked or IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked } sum: {
          if (this.Values(sum.Left) is not { } left || this.Values(sum.Right) is not { } right)
            return null;

          var isSum = sum.Op is IrBinaryOp.Add or IrBinaryOp.AddChecked;
          if (sum.Op is IrBinaryOp.Add or IrBinaryOp.Subtract && !Holds(sum.Type, isSum ? left + right : left - right))
            return null;
          return this.Added(local, sum.Left) is { } gain ? isSum ? gain + right : gain - right
            : isSum && this.Added(local, sum.Right) is { } behind ? behind + left
            : null;
        }
        default:
          return null;
      }
    }

    /// <summary>Whether a type holds each of some whole numbers exactly.</summary>
    private static bool Holds(IrType type, Interval values) => type.IsInteger ? type.Bits <= 64 && values.IsIn(type) : type == IrType.F64 && values.IsExact;

    /// <summary>
    /// A state in a loop with what the number of its passes says. Of the passes that were followed by another one, each
    /// added to a variable what <paramref name="passed"/> says; where one lost at least 3 in each and began below 100, it
    /// was above 10 no longer than 30 of them.
    /// </summary>
    /// <param name="state">The state to bound: that at the head of the loop, or the one behind its test.</param>
    /// <param name="entry">The state in front of the loop.</param>
    /// <param name="passed">The state at the end of a pass that another one follows.</param>
    /// <param name="counted">Where the passes are counted: <paramref name="passed"/> for those in front of the head, <paramref name="state"/> for those in front of a test that held.</param>
    private State Bounded(State state, State entry, State passed, State counted) {
      var loop = this._loops[^1];
      // Behind the test a pass has begun, and its condition may have added something.
      var begun = ReferenceEquals(state, counted);
      Interval Part(IrLocal gained) => begun ? counted.TryGetValue(gained, out var part) ? part : Interval.All : new(0, 0);

      Int128? most = null;
      foreach (var (local, gained) in loop) {
        if (!passed.TryGetValue(gained, out var gain) || Known(entry, local) is not { } first || Known(counted, local) is not { } last)
          continue;

        var part = Part(gained);
        if (gain.Low <= 0 && gain.High >= 0 || !part.IsExact)
          continue;
        var way = gain.High < 0 ? first.High - last.Low + part.High : last.High - part.Low - first.Low;
        var passes = Int128.Max(0, way) / (gain.High < 0 ? -gain.High : gain.Low);
        if (passes < (most ?? _mostPasses))
          most = passes;
      }

      if (most is not { } count)
        return state;

      foreach (var (local, gained) in loop) {
        if (!passed.TryGetValue(gained, out var gain) || Part(gained) is not { IsExact: true } part)
          continue;

        var all = new Interval(Int128.Min(0, gain.Low * count), Int128.Max(0, gain.High * count)) + part;
        // What the passes of this loop add to the variable, they add to a pass of each loop around it as well.
        foreach (var counter in this._loops.SkipLast(1).Select(outer => outer.GetValueOrDefault(local)).OfType<IrLocal>().Prepend(local))
          if (state.TryGetValue(counter, out var here) && entry.TryGetValue(counter, out var first) && here.And(first + all) is { } bounded)
            state = state.SetItem(counter, bounded);
      }

      return state;
    }

    /// <summary>The values of a variable in a state, or those of its type.</summary>
    private static Interval? Known(State state, IrLocal local)
      => state.TryGetValue(local, out var known) ? known : local.Type is { IsInteger: true, Bits: <= 64 } ? Interval.Of(local.Type) : null;

  }

}
