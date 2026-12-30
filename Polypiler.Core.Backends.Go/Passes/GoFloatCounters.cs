using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0030 that reads the conditions of loops: an <c>f64</c> variable the step of a loop writes and
/// its condition bounds, <c>for (let i = 0; i &lt; s.length; i += 2)</c>, holds the whole numbers of an interval and
/// becomes an <c>i32</c> or <c>i64</c>. <see cref="IrIntegralFloats"/>, which runs behind it, then computes the
/// trees that read it with integers. So does a position, a variable the passes of loops bounded by something else
/// move by steps: <c>pos += 4</c> in <c>for (let i = 0; i &lt; blocks; i++)</c>. An interval is the union of the
/// values written to a variable, found to a fixed point; in a loop, up to its step, the condition narrows it.
/// Every value inside <c>±2^53</c> is one a double holds exactly, so no float operation rounded. A parameter is such a
/// variable too, which the calls of the module write, a global nothing writes is the number it begins with, and a call
/// gives what its function returns.
/// </summary>
public static partial class GoFloatCounters {

  /// <summary>The bound no value of an interval reaches: from here on a double skips integers.</summary>
  private const double Limit = 9007199254740992.0;

  /// <summary>The bound of the dividends whose quotients by a whole number are on the side of every whole number they belong to, or equal to it.</summary>
  private const long Exact = 1L << 52;

  /// <summary>
  /// The most times a program is taken to run one step of a variable: six days and a half at one a nanosecond. A position
  /// that begins near 0 and steps by less than 16 stays below <c>2^53</c> until then, whatever bounds its loops.
  /// </summary>
  private const long MostSteps = 1L << 49;

  /// <summary>The most rounds the intervals take to settle before the variables still growing are given up.</summary>
  private const int Rounds = 16;

  /// <summary>The module with the counters of its loops made integers.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return new Calls(module).Lowered();
  }

  /// <summary>The whole numbers from one to another; none where the lowest is above the highest.</summary>
  private readonly record struct Interval(Int128 Low, Int128 High) {

    public static readonly Interval None = new(1, 0);

    public bool IsNone => this.Low > this.High;

    public bool Fits => this.IsNone || (this.Low >= int.MinValue && this.High <= int.MaxValue);

    public Interval With(Interval other) => this.IsNone ? other : other.IsNone ? this : new(Int128.Min(this.Low, other.Low), Int128.Max(this.High, other.High));

    /// <summary>The smaller or the larger of a number of each interval.</summary>
    public static Interval Chosen(IrIntrinsicOp op, Interval left, Interval right)
      => left.IsNone || right.IsNone ? None
        : op == IrIntrinsicOp.Min ? new(Int128.Min(left.Low, right.Low), Int128.Min(left.High, right.High)) : new(Int128.Max(left.Low, right.Low), Int128.Max(left.High, right.High));

    /// <summary>What an operator makes of two intervals; <see langword="null"/> where a double may round.</summary>
    public static Interval? Of(IrBinaryOp op, Interval left, Interval right) {
      if (left.IsNone || right.IsNone)
        return None;

      if (op == IrBinaryOp.Add)
        return Exact(left.Low + right.Low, left.High + right.High);
      if (op == IrBinaryOp.Subtract)
        return Exact(left.Low - right.High, left.High - right.Low);
      if (op == IrBinaryOp.Remainder)
        // The sign is the dividend's; no divisor is zero.
        return right.Low > 0 ? new(left.Low >= 0 ? 0 : Int128.Max(left.Low, 1 - right.High), left.High <= 0 ? 0 : Int128.Min(left.High, right.High - 1)) : null;

      Int128[] products = [left.Low * right.Low, left.Low * right.High, left.High * right.Low, left.High * right.High];
      return Exact(products.Min(), products.Max());
    }

    private static Interval? Exact(Int128 low, Int128 high) => low > -(Int128)Limit && high < (Int128)Limit ? new(low, high) : null;

  }

  /// <summary>A bound nothing is known of: farther than any number an interval has.</summary>
  private static readonly Interval _any = new(-((Int128)1 << 100), (Int128)1 << 100);

  /// <summary>How many variables a bound is followed through.</summary>
  private const int Depth = 3;

  /// <summary>A comparison of a variable with a bound, known to hold: a condition that did, or the check of a conversion that let the variable through.</summary>
  private sealed record Guard(IrLocal Local, IrBinaryOp Op, IrExpr Bound, bool IsCheck = false);

  /// <summary>A value written to a variable, and what holds where it is.</summary>
  private sealed record Write(IrExpr Value, IReadOnlyList<Guard> Guards);

  /// <summary>A comparison that ends a loop: its variable, which nothing but one statement of every pass writes, by a step towards the bound.</summary>
  private sealed record Course(Guard Guard, IrExpr Start, Int128 By);

  /// <summary>A loop, by the comparisons that end it; none where nothing says how often it runs.</summary>
  private sealed record Loop(IReadOnlyList<Course> Courses);

  /// <summary>The number a tree of numbers, constants and globals nothing writes is, as the module computes it; <see langword="null"/> for any other expression.</summary>
  private static double? Number(IrExpr expression, IReadOnlyDictionary<string, double> constants) => expression switch {
    IrConst { Type.Kind: IrTypeKind.F64 } constant => BitConverter.Int64BitsToDouble(constant.Value),
    IrConst { Type: { IsInteger: true, Bits: <= 32 } } constant => constant.Value,
    IrConstRef { Constant: { Type: { Kind: IrTypeKind.F64 }, Values: [var bits] } } => BitConverter.Int64BitsToDouble(bits),
    IrConstRef { Constant: { Type: { IsInteger: true, Bits: <= 32 }, Values: [var whole] } } => whole,
    IrGlobalRef { Global.Name: var name } => constants.TryGetValue(name, out var number) ? number : null,
    IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true, Bits: <= 32 } } operand } => Number(operand, constants),
    IrIntrinsic { Op: IrIntrinsicOp.Floor, Type.Kind: IrTypeKind.F64, Arguments: [var argument] } => Number(argument, constants) is { } floored ? Math.Floor(floored) : null,
    IrIntrinsic { Op: IrIntrinsicOp.Truncate, Type.Kind: IrTypeKind.F64, Arguments: [var argument] } => Number(argument, constants) is { } cut ? Math.Truncate(cut) : null,
    IrBinary { Type.Kind: IrTypeKind.F64 } binary when Number(binary.Left, constants) is { } left && Number(binary.Right, constants) is { } right => binary.Op switch {
      IrBinaryOp.Add => left + right,
      IrBinaryOp.Subtract => left - right,
      IrBinaryOp.Multiply => left * right,
      IrBinaryOp.Divide => left / right,
      IrBinaryOp.Remainder => left % right,
      _ => null
    },
    _ => null
  };

  private static readonly IrConst _one = new(IrType.F64, BitConverter.DoubleToInt64Bits(1));

  /// <summary>A loop nothing is known of.</summary>
  private static readonly Loop _unknown = new([]);

  /// <summary>A step of a variable, the loops that repeat it since the variable was declared, and how far it goes.</summary>
  private sealed record Stride(IrExpr By, bool Down, IReadOnlyList<Guard> Guards, IReadOnlyList<Loop> Loops);

  /// <summary>One function. Its body is walked once to find what is written where, and once more to retype it.</summary>
  /// <param name="function">The function.</param>
  /// <param name="parameters">Its <c>f64</c> parameters the calls of the module are followed for.</param>
  /// <param name="constants">The numbers of the globals nothing writes, by name.</param>
  /// <param name="results">What a call in the function gives; <see langword="null"/> where it need not be a whole number.</param>
  private sealed partial class Counters(IrFunction function, IReadOnlyList<IrLocal> parameters, IReadOnlyDictionary<string, double> constants, Func<Counters, Site, Interval?> results) {

    /// <summary>The values written to each <c>f64</c> variable of the function, and to the integers it computes with as floats.</summary>
    private readonly Dictionary<IrLocal, List<Write>> _writes = Numbers(function).Concat(parameters).Distinct().ToDictionary(local => local, _ => new List<Write>());

    /// <summary>What the calls pass for the parameters; none for one that is given up.</summary>
    public Dictionary<IrLocal, Interval> Given { get; } = parameters.ToDictionary(parameter => parameter, _ => Interval.None);

    /// <summary>What the function returns, by the intervals settled last; none before that, <see langword="null"/> where it need not be a whole number, or may be <c>-0</c>.</summary>
    public Interval? Returned {
      get {
        var returned = Interval.None;
        foreach (var write in this._returns)
          if (this.Argument(write.Value, write.Guards) is { } interval)
            returned = returned.With(interval);
          else
            return null;

        return returned;
      }
    }

    /// <summary>The integer the function returns instead of its <c>f64</c>; <see langword="null"/> where it returns what it did.</summary>
    public IrType? Result { get; set; }

    /// <summary>The functions whose results something that is an integer is made of.</summary>
    public HashSet<string> Wanted { get; } = new(StringComparer.Ordinal);

    /// <summary>The values an <c>f64</c> function returns.</summary>
    private readonly List<Write> _returns = [];

    /// <summary>The calls by name in the function, those inside closures left out.</summary>
    public List<Site> Sites { get; } = [];

    /// <summary>The variables written in a way no value stands for, or seen by a closure.</summary>
    private readonly HashSet<IrLocal> _pinned = [];

    private Dictionary<IrLocal, Interval> _intervals = [];

    /// <summary>The strides of a variable, by the writes they are.</summary>
    private readonly Dictionary<Write, Stride> _strides = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables whose interval comes from how often their steps run.</summary>
    private readonly HashSet<IrLocal> _positions = [];

    /// <summary>The positions nothing but the time their steps take bounds (<see cref="MostSteps"/>). One is an integer where something reads it as one, not for being a counter.</summary>
    private readonly HashSet<IrLocal> _timed = [];

    /// <summary>The variables only the checks of conversions bound: of any other the conditions say as much, and more.</summary>
    private readonly HashSet<IrLocal> _checked = [];

    /// <summary>The trees of floats converted to an integer.</summary>
    private readonly List<Write> _converted = [];

    /// <summary>The trees of floats compared with an integer.</summary>
    private readonly List<Write> _compared = [];

    /// <summary>The trees of floats comparisons are made of.</summary>
    private readonly List<IrExpr> _tested = [];

    /// <summary>The loops around the statement being walked, from the outside in.</summary>
    private readonly List<Loop> _loops = [];

    /// <summary>How many loops were around the declaration of a variable in scope.</summary>
    private readonly Dictionary<IrLocal, int> _declared = [];

    /// <summary>The block of the statement being walked, and its place there.</summary>
    private (IrBlock Block, int Index) _at;

    /// <summary>What holds at the end of the block walked last.</summary>
    private IReadOnlyList<Guard> _ending = [];

    private readonly Dictionary<IrLocal, IrLocal> _retyped = [];

    /// <summary>The function whose copy takes a call; <see langword="null"/> while the body is walked for what it writes.</summary>
    private Func<Site, Callee?>? _callees;

    /// <summary>Whether the function has a variable to look at, or may read a constant of the module.</summary>
    public bool HasFloats => this._writes.Count > 0 || constants.Count > 0;

    /// <summary>Finds what is written where, and the calls.</summary>
    public void Walk() => this.Block(function.Body, []);

    /// <summary>What an argument may be, by the intervals settled last; <see langword="null"/> where it need not be a whole number, or may be <c>-0</c>.</summary>
    public Interval? Argument(IrExpr argument, IReadOnlyList<Guard> guards) => this.NegativeZero(argument, guards) ? null : this.Of(argument, guards);

    /// <summary>The integer a parameter became; <see langword="null"/> where it stays a float.</summary>
    public IrLocal? Retyped(IrLocal parameter) => this._retyped.GetValueOrDefault(parameter);

    /// <summary>
    /// Chooses the variables that become integers: the counters, and those read as integers or compared with one, the parameters among them,
    /// both themselves or through other variables, the arguments of parameters that are integers, and with them all
    /// the variables they start from, step by and are compared with. The functions whose results they hold, or that are
    /// read as integers themselves, are <see cref="Wanted"/>.
    /// </summary>
    /// <param name="passed">The arguments of parameters that are integers.</param>
    /// <returns>Whether that chose any more than the last time.</returns>
    public bool Choose(IEnumerable<IrExpr> passed) {
      var before = this._retyped.Count + this.Wanted.Count;
      var pending = new Queue<IrLocal>(this._intervals.Keys.Where(local => !local.Type.IsInteger && !this._timed.Contains(local) && this._writes[local].Any(write => write.Guards.Any(guard => guard.Local == local) && Leaves(write.Value).Contains(local))));
      var trees = this._converted.Concat(this._compared).Where(tree => this.Of(tree.Value, tree.Guards) is not null).Select(tree => tree.Value).Concat(passed);
      foreach (var tree in this.Result is null ? trees : trees.Concat(this._returns.Select(write => write.Value)))
        Read(tree);

      while (pending.TryDequeue(out var local)) {
        if (local.Type.IsInteger || this._retyped.ContainsKey(local) || !this._intervals.TryGetValue(local, out var interval))
          continue;

        this._retyped[local] = this.Named(local.Name, Held(interval));
        foreach (var write in this._writes[local])
          foreach (var read in write.Guards.Where(guard => guard.Local == local).Select(guard => guard.Bound).Append(write.Value))
            Read(read);
      }

      return this._retyped.Count + this.Wanted.Count > before;

      void Read(IrExpr tree) {
        foreach (var local in Leaves(tree))
          pending.Enqueue(local);
        this.Wanted.UnionWith(Made(tree).Select(call => Site.Of(call, [])!.Function));
      }
    }

    /// <summary>The integer type that holds an interval.</summary>
    public static IrType Held(Interval interval) => interval.Fits ? IrType.I32 : IrType.I64;

    /// <summary>The function with the variables chosen made integers, and the calls that pass integers calling what takes them.</summary>
    /// <param name="callees">The function a call goes to; <see langword="null"/> for a call that stays.</param>
    public IrFunction Lowered(Func<Site, Callee?> callees) {
      if (this._retyped.Count == 0 && this.Result is null && !this._converted.Any(tree => this.IsConstant(tree.Value)) && !this._converted.Select(tree => tree.Value).Concat(this._tested).Any(this.Counts) && this.Sites.All(site => callees(site) is null))
        return function;

      this._callees = callees;
      return function with {
        ReturnType = this.Result ?? function.ReturnType,
        Parameters = [.. function.Parameters.Select(parameter => this._retyped.GetValueOrDefault(parameter, parameter))],
        Locals = [.. function.Locals.Select(local => this._retyped.GetValueOrDefault(local, local))],
        Body = this.Block(function.Body, [])
      };
    }

    /// <summary>A call with the integers its function takes; <see langword="null"/> for any other expression and a call that stays.</summary>
    private IrExpr? Called(IrExpr expression, IReadOnlyList<Guard> guards) {
      if (Site.Of(expression, guards) is not { } site)
        return null;

      if (this._callees is null) {
        this.Sites.Add(site);
        return null;
      }

      if (this._callees(site) is not { } callee)
        return null;

      IReadOnlyList<IrExpr> arguments = [.. site.Arguments.Zip(callee.Types, (argument, type) => type is null ? this.Expression(argument, guards) : this.Typed(argument, type, guards))];
      return expression is IrMethodCall { Target: var target } method
        ? method with { Type = callee.Result ?? method.Type, Target = target is null ? null : this.Expression(target, guards), Arguments = arguments }
        : (IrCall)expression with { Function = callee.Name, Type = callee.Result ?? expression.Type, Arguments = arguments };
    }

    /// <summary>The variables a tree of floats reads itself.</summary>
    private static IEnumerable<IrLocal> Leaves(IrExpr expression) => expression switch {
      IrLocalRef reference => [reference.Local],
      IrStep { Target: IrLocalRef stepped } => [stepped.Local],
      IrBind bind => [bind.Local],
      _ => Inner(expression).SelectMany(Leaves)
    };

    /// <summary>The calls a tree of floats is made of itself.</summary>
    private static IEnumerable<IrExpr> Made(IrExpr expression) => expression switch {
      IrCall { Type.Kind: IrTypeKind.F64 } or IrMethodCall { Type.Kind: IrTypeKind.F64 } => [expression],
      _ => Inner(expression).SelectMany(Made)
    };

    /// <summary>The trees of floats an operator, a minimum, a rounding or a choice is made of; none for any other expression.</summary>
    private static IReadOnlyList<IrExpr> Inner(IrExpr expression) => expression switch {
      IrBinary { Type.Kind: IrTypeKind.F64 } binary => [binary.Left, binary.Right],
      IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max or IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate, Type.Kind: IrTypeKind.F64 } made => made.Arguments,
      IrConditional { Type.Kind: IrTypeKind.F64 } choice => [choice.WhenTrue, choice.WhenFalse],
      _ => []
    };

    /// <summary>The trees an expression is made of itself, and what holds where they are computed: the condition of a choice in the number it chooses.</summary>
    private IEnumerable<(IrExpr Tree, IReadOnlyList<Guard> Guards)> Parts(IrExpr expression, IReadOnlyList<Guard> guards)
      => expression is IrConditional choice
        ? [(choice.WhenTrue, this.Behind(choice.Condition, guards, choice.WhenTrue)), (choice.WhenFalse, guards)]
        : Inner(expression).Select(part => (part, guards));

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
    public void Settle() {
      this._positions.Clear();
      this._checked.Clear();
      this._timed.Clear();
      var open = this._writes.Keys.Where(local => !this._pinned.Contains(local) && (this.Given.ContainsKey(local) || !parameters.Contains(local))).ToHashSet();
      while (open.Count > 0) {
        this._intervals = open.ToDictionary(local => local, this.First);
        var leaving = new HashSet<IrLocal>();
        for (var round = 0; leaving.Count == 0; ++round) {
          var growing = new HashSet<IrLocal>();
          foreach (var local in open)
            foreach (var write in this._writes[local].Where(write => !this._positions.Contains(local) || !this._strides.ContainsKey(write)))
              if (this.Reached(local, write) is not { } interval || this.NegativeZero(write.Value, write.Guards)) {
                leaving.Add(local);
              } else if (this._intervals[local].With(interval) is var grown && grown != this._intervals[local]) {
                this._intervals[local] = grown;
                growing.Add(local);
              }

          foreach (var local in open.Where(this._positions.Contains))
            if (this.Moved(local) is not { } interval) {
              leaving.Add(local);
            } else if (interval != this._intervals[local]) {
              this._intervals[local] = interval;
              growing.Add(local);
            }

          if (leaving.Count == 0 && growing.Count == 0) {
            // An integer nothing reachable writes is any number, as it was.
            foreach (var local in open.Where(local => local.Type.IsInteger && this._intervals[local].IsNone))
              this._intervals.Remove(local);
            return;
          }

          if (round == Rounds)
            leaving.UnionWith(growing);
        }

        // What no condition bounds may still be bounded by how often its steps run.
        var positions = leaving.Where(local => !this._positions.Contains(local) && !this._checked.Contains(local) && this._writes[local].Any(this._strides.ContainsKey)).ToList();
        this._positions.UnionWith(positions);
        if (positions.Count > 0)
          continue;

        // The checks last: a counter they alone bound has 64 bits.
        var let = leaving.Where(local => !this._checked.Contains(local) && !this._timed.Contains(local) && this._writes[local].Any(write => write.Guards.Any(guard => guard.IsCheck && guard.Local == local))).ToList();
        this._checked.UnionWith(let);
        this._positions.ExceptWith(let);
        if (let.Count > 0)
          continue;

        // And then the time the steps take.
        var timed = leaving.Where(local => !this._timed.Contains(local) && this._writes[local].Any(this._strides.ContainsKey)).ToList();
        this._timed.UnionWith(timed);
        this._positions.UnionWith(timed);
        this._checked.ExceptWith(timed);
        if (timed.Count == 0)
          open.ExceptWith(leaving);
      }

      this._intervals = [];
    }

    /// <summary>What a variable holds before anything is written to it: what the calls pass for a parameter.</summary>
    private Interval First(IrLocal local) => this.Given.TryGetValue(local, out var given) ? given : Interval.None;

    /// <summary>
    /// The interval of a value written. A step that grows its variable is taken to go on up to what its guards let
    /// it: one step a round would never reach a length.
    /// </summary>
    private Interval? Reached(IrLocal local, Write write) {
      var before = this._intervals[local];
      var first = this.Written(local, write);
      if (first is not { IsNone: false } next || before.IsNone)
        return first;

      // The second try leaves room for the sum a remainder is taken of, (p + 1) % 72.
      var half = local.Type.IsInteger ? Values(local.Type).High / 2 : (Int128)Limit / 2;
      // An integer has any number where the sum may wrap, and no fewer.
      var reached = local.Type.IsInteger ? Half() ?? To(Values(local.Type).High) : To((Int128)Limit - 1) ?? Half();
      this._intervals[local] = before;
      // Nothing stops it: it grows by its steps until the rounds are over.
      return (reached ?? next).With(next);

      Interval? Half() => To(half) is { } inside && inside.Low > -half && inside.High < half ? inside : null;

      Interval? To(Int128 far) {
        this._intervals[local] = new(next.Low < before.Low ? -far : before.Low, next.High > before.High ? far : before.High);
        return this.Written(local, write);
      }
    }

    /// <summary>
    /// The interval of a position: the values written to it otherwise, moved by every step as often as the loops
    /// since its declaration repeat it, or, where nothing says how often, a program can. <see langword="null"/> where it gets too far.
    /// </summary>
    private Interval? Moved(IrLocal local) {
      var before = this._intervals[local];
      var from = this.First(local);
      Int128 down = 0, up = 0;
      foreach (var write in this._writes[local]) {
        if (!this._strides.TryGetValue(write, out var stride)) {
          if (this.Of(write.Value, write.Guards) is not { } first)
            return null;

          from = from.With(first);
          continue;
        }

        if (this.Of(stride.By, stride.Guards) is not { } by)
          return null;

        Int128 times = 1;
        foreach (var loop in stride.Loops)
          if (this._timed.Contains(local))
            times = Int128.Min(times * (this.Passes(loop) ?? MostSteps), MostSteps);
          else if (this.Passes(loop) is not { } passes || (times *= passes) >= (Int128)Limit)
            return null;

        if (by.IsNone)
          continue;

        var (low, high) = stride.Down ? (-by.High, -by.Low) : (by.Low, by.High);
        down += times * Int128.Min(low, 0);
        up += times * Int128.Max(high, 0);
      }

      if (from.IsNone)
        return before;

      var moved = new Interval(from.Low + down, from.High + up);
      return moved.Low > -(Int128)Limit && moved.High < (Int128)Limit && (!local.Type.IsInteger || Inside(moved, local.Type) is not null) ? before.With(moved) : null;
    }

    /// <summary>The most passes a loop makes; <see langword="null"/> where nothing says.</summary>
    private Int128? Passes(Loop loop) {
      Int128? least = null;
      foreach (var (guard, start, by) in loop.Courses) {
        if (this._pinned.Contains(guard.Local) || this.Of(start, []) is not { } from)
          continue;

        // Counted down is counted up with the signs turned.
        var bound = this.Range(guard.Bound);
        var up = guard.Op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual;
        if (!bound.IsNone && (up ? bound.High == _any.High : bound.Low == _any.Low))
          continue;

        var last = (up ? bound.High : -bound.Low) - (guard.Op is IrBinaryOp.Less or IrBinaryOp.Greater ? 1 : 0);
        var passes = from.IsNone || bound.IsNone ? 0 : Int128.Max(0, last - (up ? from.Low : -from.High) + by) / by;
        // An integer the last step takes out of its type begins again at the other end.
        if (guard.Local.Type.IsInteger && Values(guard.Local.Type) is var type && last + by > (up ? type.High : -type.Low))
          continue;

        least = least is { } other ? Int128.Min(other, passes) : passes;
      }

      return least;
    }

    /// <summary>Whether a tree is a number computed from constants of the module and globals nothing writes.</summary>
    private bool IsConstant(IrExpr tree) => tree is not IrConst && Number(tree, constants) is not null;

    /// <summary>The interval of a tree of whole numbers, every partial result included; <see langword="null"/> for any other expression.</summary>
    private Interval? Of(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      { Type.Kind: IrTypeKind.F64 } when Number(expression, constants) is { } value => Math.Abs(value) < Limit && Math.Truncate(value) == value ? new((Int128)value, (Int128)value) : null,
      IrConst { Type: { IsInteger: true, Bits: <= 32 } } constant => new(constant.Value, constant.Value),
      IrLocalRef { Type.Kind: IrTypeKind.F64 } reference => this._intervals.TryGetValue(reference.Local, out var interval) ? this.Guarded(reference.Local, interval, guards) : null,
      // The value from before a step or behind it, both among those the variable holds.
      IrStep { Type.Kind: IrTypeKind.F64, Target: IrLocalRef stepped } => this._intervals.TryGetValue(stepped.Local, out var held) ? this.Guarded(stepped.Local, held, guards) : null,
      IrBind { Type.Kind: IrTypeKind.F64 } bind => this._intervals.ContainsKey(bind.Local) ? this.Of(bind.Value, guards) : null,
      IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true, Bits: <= 32 } } operand } => this.Whole(operand, guards),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 } binary
        => this.Of(binary.Left, guards) is { } left && this.Of(binary.Right, guards) is { } right ? Interval.Of(binary.Op, left, right) : null,
      IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Type.Kind: IrTypeKind.F64, Arguments: [var first, var second] } chosen
        => this.Of(first, guards) is { } one && this.Of(second, guards) is { } other ? Interval.Chosen(chosen.Op, one, other) : null,
      IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate, Type.Kind: IrTypeKind.F64, Arguments: [var rounded] }
        => this.Quotient(expression, guards) is var (dividend, by) ? this.Of(dividend, guards) is { IsNone: false } all ? new(Down(all.Low, by), Down(all.High, by)) : Interval.None : this.Of(rounded, guards),
      IrConditional { Type.Kind: IrTypeKind.F64 } choice
        => this.Of(choice.WhenTrue, this.Behind(choice.Condition, guards, choice.WhenTrue)) is { } yes && this.Of(choice.WhenFalse, guards) is { } no ? yes.With(no) : null,
      IrCall { Type.Kind: IrTypeKind.F64 } or IrMethodCall { Type.Kind: IrTypeKind.F64 } => Site.Of(expression, guards) is { } site ? results(this, site) : null,
      { Type: { IsInteger: true, Bits: <= 32 } } => this.Whole(expression, guards),
      _ => null
    };

    /// <summary>
    /// The dividend and the divisor of a whole number divided by a positive constant and rounded: <c>floor(x / 4)</c>, and
    /// <c>x + 3</c> by 4 for <c>ceil(x / 4)</c>. <see langword="null"/> for any other expression, and where the dividend may
    /// be negative, which integers cut towards zero - but for the floor by a power of two, which a shift is - or so large that
    /// the quotient of doubles rounds to another whole number.
    /// </summary>
    private (IrExpr Dividend, Int128 By)? Quotient(IrExpr expression, IReadOnlyList<Guard> guards) {
      if (expression is not IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate, Arguments: [IrBinary { Op: IrBinaryOp.Divide } quotient] } rounding
          || this.Divisor(quotient) is not { } by || this.Of(quotient.Left, guards) is not { } dividend || (!dividend.IsNone && ((dividend.Low < 0 && (rounding.Op != IrIntrinsicOp.Floor || !Int128.IsPow2(by))) || dividend.Low <= -Exact || dividend.High + by >= Exact)))
        return null;

      return (rounding.Op == IrIntrinsicOp.Ceiling && by > 1 ? Plus(quotient.Left, by - 1) : quotient.Left, by);
    }

    /// <summary>The positive whole constant a quotient divides by, small enough for an <c>i32</c>; <see langword="null"/> for any other divisor.</summary>
    private Int128? Divisor(IrBinary quotient) => Number(quotient.Right, constants) is { } by && by >= 1 && by <= int.MaxValue && Math.Truncate(by) == by ? (Int128)by : null;

    /// <summary>The numbers a bound lies between, which need not be whole itself; <see cref="_any"/> where nothing is known of it. A bound that is no number makes its comparison false.</summary>
    /// <param name="bound">The bound.</param>
    /// <param name="depth">How many variables may still be followed to what is written to them.</param>
    private Interval Range(IrExpr bound, int depth = Depth) {
      if (this.Of(bound, []) is { } whole)
        return whole;

      switch (bound) {
        case IrLocalRef { Local: var local } when depth > 0 && !this._pinned.Contains(local) && !parameters.Contains(local) && this._writes.TryGetValue(local, out var writes):
          return writes.Aggregate(Interval.None, (all, write) => all.With(this.Range(write.Value, depth - 1)));
        case IrConditional choice:
          return this.Range(choice.WhenTrue, depth).With(this.Range(choice.WhenFalse, depth));
        case IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var second] } chosen:
          return Interval.Chosen(chosen.Op, this.Range(first, depth), this.Range(second, depth));
        case IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate, Arguments: [var rounded] }:
          return this.Range(rounded, depth);
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum:
          var (left, right) = (this.Range(sum.Left, depth), this.Range(sum.Right, depth));
          return left.IsNone || right.IsNone ? Interval.None
            : sum.Op == IrBinaryOp.Add ? Between(left.Low + right.Low, left.High + right.High) : Between(left.Low - right.High, left.High - right.Low);
        case IrBinary { Op: IrBinaryOp.Divide } quotient when this.Divisor(quotient) is { } by:
          var dividend = this.Range(quotient.Left, depth);
          return dividend.IsNone ? dividend : Between(dividend.Low == _any.Low ? dividend.Low : Down(dividend.Low, by), dividend.High == _any.High ? dividend.High : -Down(-dividend.High, by));
        default:
          return _any;
      }

      // Whole numbers below 2^53 are doubles, so a rounded number never passes them.
      static Interval Between(Int128 low, Int128 high) => new(low > -(Int128)Limit ? low : _any.Low, high < (Int128)Limit ? high : _any.High);
    }

    /// <summary>The largest whole number not above a quotient by a positive number.</summary>
    private static Int128 Down(Int128 number, Int128 by) => number >= 0 ? number / by : -((-number + by - 1) / by);

    /// <summary>The interval of an integer: a number, a length, a whole number converted, what a mask leaves, or any value of its type.</summary>
    private Interval Whole(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      IrConst constant => new(constant.Value, constant.Value),
      _ when this.Integral(expression, guards, expression.Type) is { } known => known,
      IrConstRef or IrGlobalRef when Number(expression, constants) is { } value => new((Int128)value, (Int128)value),
      IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength } or IrCollection { Op: IrCollectionOp.ListCount } => new(0, int.MaxValue),
      IrConvert { Operand.Type.Kind: IrTypeKind.F64 } conversion when this.Held(conversion, guards) is { } held => held,
      // The bits a mask leaves: x & 255.
      IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: >= 0 } mask } => new(0, mask.Value),
      IrBinary { Op: IrBinaryOp.And, Left: IrConst { Value: >= 0 } mask } => new(0, mask.Value),
      IrLocalRef reference => this.Whole(reference.Local, Depth),
      _ => Values(expression.Type)
    };

    private static Interval Values(IrType type) => type.IsSigned ? new(-((Int128)1 << (type.Bits - 1)), ((Int128)1 << (type.Bits - 1)) - 1) : new(0, ((Int128)1 << type.Bits) - 1);

    /// <summary>The interval of a whole number converted to an integer type that holds it; <see langword="null"/> where it may not.</summary>
    private Interval? Held(IrConvert conversion, IReadOnlyList<Guard> guards)
      => this.Of(conversion.Operand, guards) is { IsNone: false } held && Values(conversion.Type).With(held) == Values(conversion.Type) ? held : null;

    /// <summary>
    /// Whether the conditions alone say that a type holds a whole number. What only an earlier check says leaves the check
    /// in place: Go's test of the index is one already, and the same index is the same expression to what looks for it.
    /// </summary>
    private bool Fits(IrConvert conversion, IReadOnlyList<Guard> guards) => this.Held(conversion, Conditions(guards)) is not null;

    /// <summary>What holds without what only a check says.</summary>
    private static IReadOnlyList<Guard> Conditions(IReadOnlyList<Guard> guards) => guards.Any(guard => guard.IsCheck) ? [.. guards.Where(guard => !guard.IsCheck)] : guards;

    /// <summary>Whether an expression with an interval does nothing and never traps.</summary>
    private bool Idle(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      IrConvert { Operand.Type.Kind: IrTypeKind.F64 } conversion => (conversion.Contract == IrConversion.Saturate || this.Held(conversion, guards) is not null) && this.Idle(conversion.Operand, guards),
      IrConvert { Type.Kind: IrTypeKind.F64 } conversion => this.Idle(conversion.Operand, guards),
      IrBinary { Type.Kind: IrTypeKind.F64 } or IrIntrinsic { Type.Kind: IrTypeKind.F64 } when Inner(expression) is { Count: > 0 } inner => inner.All(part => this.Idle(part, guards)),
      _ => IrPurity.IsPure(expression)
    };

    /// <summary>An interval without what the comparisons known to hold leave out.</summary>
    private Interval Guarded(IrLocal local, Interval interval, IReadOnlyList<Guard> guards) {
      foreach (var guard in guards.Where(guard => guard.Local == local && (!guard.IsCheck || this._checked.Contains(local))))
        // The bound may be any value it ever has: what holds of it here need not have held where it was compared.
        interval = this.Range(guard.Bound) is var bound && bound.IsNone ? bound : guard.Op switch {
          IrBinaryOp.Less => interval with { High = Int128.Min(interval.High, bound.High - 1) },
          IrBinaryOp.LessOrEqual => interval with { High = Int128.Min(interval.High, bound.High) },
          IrBinaryOp.Greater => interval with { Low = Int128.Max(interval.Low, bound.Low + 1) },
          _ => interval with { Low = Int128.Max(interval.Low, bound.Low) }
        };

      return interval.IsNone ? Interval.None : interval;
    }

    /// <summary>Whether a tree of whole numbers may be <c>-0</c>, which no integer is; a variable with an interval never is.</summary>
    private bool NegativeZero(IrExpr expression, IReadOnlyList<Guard> guards) {
      if (expression.Type.IsInteger)
        return false;
      if (Number(expression, constants) is { } value)
        return value == 0 && double.IsNegative(value);
      if (expression is IrBind bind)
        return this.NegativeZero(bind.Value, guards);
      if (this.Quotient(expression, guards) is var (dividend, _))
        return this.NegativeZero(dividend, guards);
      if (expression is not IrBinary binary)
        return this.Parts(expression, guards).Any(part => this.NegativeZero(part.Tree, part.Guards));
      // A sum is -0 where both operands are, a difference where -0 loses +0: (x % n + n) % n never is (#4169).
      if (binary.Op == IrBinaryOp.Add)
        return this.NegativeZero(binary.Left, guards) && this.NegativeZero(binary.Right, guards);
      if (binary.Op == IrBinaryOp.Subtract)
        return this.NegativeZero(binary.Left, guards) && !(this.Of(binary.Right, guards) is { } taken && (taken.Low > 0 || taken.High < 0));
      if (this.NegativeZero(binary.Left, guards) || this.NegativeZero(binary.Right, guards))
        return true;

      if (binary.Op == IrBinaryOp.Remainder)
        return this.Of(binary.Left, guards) is { } divided && divided.Low < 0;

      // Only a product of zero and a negative number is left.
      return binary.Op == IrBinaryOp.Multiply && this.Of(binary.Left, guards) is { } left && this.Of(binary.Right, guards) is { } right
        && ((left.Low < 0 && right.Low <= 0 && right.High >= 0) || (right.Low < 0 && left.Low <= 0 && left.High >= 0));
    }

    // ---- What holds where -----------------------------------------------------------------------

    /// <summary>The comparisons a condition that holds is made of, of variables of the function with a bound.</summary>
    private IEnumerable<Guard> Holding(IrExpr condition) => this.Holding(condition, this._writes.ContainsKey);

    private IEnumerable<Guard> Holding(IrExpr condition, Func<IrLocal, bool> of) {
      if (condition is not IrBinary binary)
        return [];
      if (this.IndexTest(binary) is var (length, index, _))
        return Bounds(length, index).Where(guard => of(guard.Local));
      if (binary.Op == IrBinaryOp.LogicalAnd)
        return this.Holding(binary.Left, of).Concat(this.Holding(binary.Right, of));

      if (Turned(binary.Op) is not { } other)
        return [];

      var guards = Converted(binary, other).Where(guard => of(guard.Local)).ToList();
      if (binary.Left is IrLocalRef left && of(left.Local))
        guards.Add(new(left.Local, binary.Op, binary.Right));
      if (binary.Right is IrLocalRef right && of(right.Local))
        guards.Add(new(right.Local, other, binary.Left));
      guards.AddRange(Solved(binary.Left, binary.Op, binary.Right).Concat(Solved(binary.Right, other, binary.Left)).Where(guard => of(guard.Local)));
      return guards;
    }

    /// <summary>
    /// What the comparison of a sum or a difference says of the variables in it (#4219): <c>pos + rate &lt;= n</c> is
    /// <c>pos &lt;= n - rate</c>. Rounding keeps the order, so no sum of a whole number falls on the other side of a bound
    /// below <c>2^53</c>; <see cref="Range"/> says nothing of one farther away.
    /// </summary>
    private static IEnumerable<Guard> Solved(IrExpr side, IrBinaryOp op, IrExpr bound) {
      if (side is not IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Type.Kind: IrTypeKind.F64 } sum)
        yield break;

      if (sum.Left is IrLocalRef left)
        yield return new(left.Local, op, new IrBinary(sum.Op == IrBinaryOp.Add ? IrBinaryOp.Subtract : IrBinaryOp.Add, bound, sum.Right));
      if (sum.Right is IrLocalRef right)
        yield return sum.Op == IrBinaryOp.Add ? new(right.Local, op, new IrBinary(IrBinaryOp.Subtract, bound, sum.Left)) : new(right.Local, Turned(op)!.Value, new IrBinary(IrBinaryOp.Subtract, sum.Left, bound));
    }

    /// <summary>The comparison with its sides exchanged; <see langword="null"/> for one that is no order.</summary>
    private static IrBinaryOp? Turned(IrBinaryOp op) => op switch {
      IrBinaryOp.Less => IrBinaryOp.Greater,
      IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
      IrBinaryOp.Greater => IrBinaryOp.Less,
      IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
      _ => null
    };

    /// <summary>What holds where a condition does and none of the code behind it writes the variable; the test of an index says it of the variable it writes the index to.</summary>
    private IReadOnlyList<Guard> Behind(IrExpr condition, IReadOnlyList<Guard> guards, params IrExpr[] behind) {
      var all = behind.Append(condition).SelectMany(Written).ToList();
      if (condition is IrBinary binary && this.IndexTest(binary) is { Computed: IrBind bind })
        all.Remove(bind.Local);
      var written = all.ToHashSet();
      return [.. guards, .. this.Holding(condition).Where(guard => !written.Contains(guard.Local))];
    }

    /// <summary>
    /// The length and the index of the test the JavaScript frontend writes in front of a read that may be outside:
    /// <c>length &gt; u32(sat(index)) &amp;&amp; f64(sat(index)) == index</c>; <see langword="null"/> for any other condition.
    /// Where it writes the index to a variable, <c>sat(t = index)</c>, the index is the variable, and computed what it writes.
    /// </summary>
    private (IrExpr Length, IrExpr Index, IrExpr Computed)? IndexTest(IrBinary condition) => condition is {
      Op: IrBinaryOp.LogicalAnd,
      Left: IrBinary {
        Op: IrBinaryOp.Greater,
        Left: IrConvert { Operand: var length } counted,
        Right: IrConvert { Operand: IrConvert { Contract: IrConversion.Saturate, Operand: { Type.Kind: IrTypeKind.F64 } compared } first }
      } below,
      Right: IrBinary { Op: IrBinaryOp.Equal, Left: IrConvert { Operand: IrConvert second }, Right: var index }
    } && counted.Type == IrType.U32 && below.Right.Type == IrType.U32 && length.Type == IrType.I32 && first.Type == IrType.I32
      && (compared is IrBind bind ? new IrLocalRef(bind.Local) : compared) is var read && read.Equals(index) && second.Equals(first with { Operand = read }) && this.Whole(length, []).Low >= 0 ? (length, index, compared) : null;

    /// <summary>What an index inside says of the one variable it adds a number to: <c>i + 2 &lt; length</c> is <c>i &lt; length - 2</c>.</summary>
    private static IEnumerable<Guard> Bounds(IrExpr length, IrExpr index) {
      if (Sum(index) is not var (local, by))
        yield break;

      yield return new(local, IrBinaryOp.GreaterOrEqual, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(-by)));
      yield return new(local, IrBinaryOp.Less, new IrBinary(IrBinaryOp.Subtract, new IrConvert(IrType.F64, length), new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(by))));
    }

    /// <summary>The variable an expression is, and the number it adds to it; <see langword="null"/> for any other expression.</summary>
    private static (IrLocal Local, double By)? Sum(IrExpr expression) {
      return expression switch {
        { } when Counter(expression) is { } counter => (counter, 0),
        IrBinary { Op: IrBinaryOp.Add, Left: var left, Right: IrConst added } when Counter(left) is { } counter => (counter, Number(added)),
        IrBinary { Op: IrBinaryOp.Add, Left: IrConst added, Right: var right } when Counter(right) is { } counter => (counter, Number(added)),
        IrBinary { Op: IrBinaryOp.Subtract, Left: var left, Right: IrConst taken } when Counter(left) is { } counter => (counter, -Number(taken)),
        _ => null
      };

      static double Number(IrConst constant) => BitConverter.Int64BitsToDouble(constant.Value);
    }

    /// <summary>What a statement leaves behind: what still holds, and what the checks of its conversions have let through.</summary>
    private IReadOnlyList<Guard> Behind(IrStmt statement, IReadOnlyList<Guard> guards) {
      var kept = After(statement, guards);
      if (statement is IrBlock block) {
        IReadOnlyList<Guard> inner = [];
        foreach (var part in block.Statements)
          inner = this.Behind(part, inner);
        return Joined(kept, inner);
      }

      // What the checks of both arms have let through.
      if (statement is IrIf { Else: { } other } choice && this.Behind(choice.Then, []) is { Count: > 0 } passed)
        kept = Joined(kept, passed.Intersect(this.Behind(other, [])));

      return statement is IrIf || IrTree.Blocks(statement).Count == 0 ? Joined(kept, this.Checked(IrTree.Expressions(statement), Written(IrBodies.Statements(new IrBlock([statement]))))) : kept;
    }

    private static IReadOnlyList<Guard> Joined(IReadOnlyList<Guard> guards, IEnumerable<Guard> more) {
      var others = more.Where(guard => !guards.Contains(guard)).ToList();
      return others.Count == 0 ? guards : [.. guards, .. others];
    }

    /// <summary>
    /// What the checked conversions expressions always run say behind them, of the variables nothing there writes: a
    /// <c>v + 2</c> that was made an <c>i32</c> without a trap lies in its range.
    /// </summary>
    private IEnumerable<Guard> Checked(IEnumerable<IrExpr> expressions, IEnumerable<IrLocal> written) {
      var gone = written.ToHashSet();
      foreach (var conversion in expressions.SelectMany(Run).OfType<IrConvert>())
        if (conversion is { Contract: IrConversion.Trap, Type: { IsInteger: true, IsBigInt: false, Bits: <= 32 }, Operand.Type.Kind: IrTypeKind.F64 }
            && Sum(conversion.Operand) is var (local, by) && Math.Truncate(by) == by && Math.Abs(by) < Exact && this._writes.ContainsKey(local) && !gone.Contains(local)) {
          var (low, high) = Values(conversion.Type);
          yield return new(local, IrBinaryOp.GreaterOrEqual, Float(low - (Int128)by), true);
          yield return new(local, IrBinaryOp.LessOrEqual, Float(high - (Int128)by), true);
        }
    }

    /// <summary>The nodes of an expression that run whenever it does: of a choice, <c>&amp;&amp;</c> and <c>||</c> only what decides, and nothing of a closure or a block value.</summary>
    private static IEnumerable<IrExpr> Run(IrExpr expression) => (expression switch {
      IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } or IrConditional => IrTree.Operands(expression).Take(1),
      IrBinary or IrUnary or IrConvert or IrArrayLoad or IrArrayLength or IrNewArray or IrCall or IrMethodCall or IrNew or IrFieldLoad or IrIntrinsic or IrCollection or IrBind => IrTree.Operands(expression),
      _ => []
    }).SelectMany(Run).Prepend(expression);

    private static IrConst Float(Int128 number) => new(IrType.F64, BitConverter.DoubleToInt64Bits((double)number));

    /// <summary>The variables of the function some statements write, those of the steps and the block values in them included.</summary>
    private static IEnumerable<IrLocal> Written(IEnumerable<IrStmt> statements) => statements.SelectMany(statement => statement switch {
      IrDeclare declaration => [declaration.Local],
      IrAssign assignment => [assignment.Local],
      _ => Enumerable.Empty<IrLocal>()
    }).Concat(statements.SelectMany(IrTree.Expressions).SelectMany(Written));

    private static IEnumerable<IrLocal> Written(IrExpr expression) => IrTree.Nodes(expression).SelectMany(node => node switch {
      IrBlockValue value => Written(IrBodies.Statements(value.Body)),
      IrStep { Target: IrLocalRef stepped } => [stepped.Local],
      IrBind bind => [bind.Local],
      _ => []
    });

    /// <summary>The steps an expression runs once at most: those outside the block values and closures in it.</summary>
    private static IEnumerable<IrStep> Steps(IrExpr expression) => expression switch {
      IrBlockValue or IrLambda => [],
      IrStep step => IrTree.Operands(step).SelectMany(Steps).Prepend(step),
      _ => IrTree.Operands(expression).SelectMany(Steps)
    };

    /// <summary>
    /// What holds where the body of a loop begins, which the walk follows up to a write of the variable and behind a
    /// step of it; or, where the step of a <c>for</c> begins, of what the body does not write.
    /// </summary>
    private List<Guard> Inside(IrExpr condition, IrBlock? body) {
      var written = Written(condition).Concat(body is null ? [] : Written(IrBodies.Statements(body))).ToHashSet();
      return [.. this.Holding(condition).Where(guard => !written.Contains(guard.Local))];
    }

    /// <summary>
    /// What still holds in a statement: nothing of a variable a block value in it writes, or, where its blocks may run
    /// again or stop anywhere, those blocks. Of a variable steps in its expressions write, what holds in front of, between
    /// and behind them: <c>n &lt;= 7</c> is <c>n &lt;= 8</c> in <c>f(n++)</c>.
    /// </summary>
    private static IReadOnlyList<Guard> Kept(IrStmt statement, IReadOnlyList<Guard> guards) {
      if (guards.Count == 0 || statement is IrExprStmt { Expression: IrStep { Target: IrLocalRef } })
        return guards;

      var expressions = IrTree.Expressions(statement);
      var steps = expressions.SelectMany(Steps).Where(step => step.Target is IrLocalRef).ToLookup(step => ((IrLocalRef)step.Target).Local);
      var written = expressions.SelectMany(Written).CountBy(local => local).Where(pair => pair.Value > steps[pair.Key].Count()).Select(pair => pair.Key);
      if (statement is not (IrIf or IrBlock)) {
        written = written.Concat(IrTree.Blocks(statement).SelectMany(block => Written(IrBodies.Statements(block))));
        // The condition of a loop runs in every pass.
        if (IrTree.Blocks(statement).Count > 0)
          written = written.Concat(steps.Select(group => group.Key));
      }

      var gone = written.ToHashSet();
      return gone.Count == 0 && steps.Count == 0 ? guards
        : [.. guards.Where(guard => !gone.Contains(guard.Local) && Outlives(guard, steps[guard.Local].Any(step => !step.Increment), steps[guard.Local].Any(step => step.Increment))).Select(guard => Moved(guard, steps[guard.Local].Count(step => !step.Increment), steps[guard.Local].Count(step => step.Increment)))];
    }

    /// <summary>What still holds behind a statement: that which holds in it, but of a variable it assigns or its blocks write; a step by a constant moves the bound.</summary>
    private static IReadOnlyList<Guard> After(IrStmt statement, IReadOnlyList<Guard> guards) {
      if (guards.Count == 0 || Written(IrBodies.Statements(new IrBlock([statement]))).ToList() is not { Count: > 0 } written)
        return guards;
      if (written.Count == 1 && Stepped(statement) is var (local, by, down) && Constant(by) is { } amount)
        return [.. guards.Where(guard => guard.Local != local || Outlives(guard, down ? amount > 0 : amount < 0, down ? amount < 0 : amount > 0)).Select(guard => guard.Local != local ? guard : guard with { Bound = Plus(guard.Bound, down ? -amount : amount) })];

      var inner = statement is IrBlock block ? [block] : IrTree.Blocks(statement);
      var gone = inner.SelectMany(nested => Written(IrBodies.Statements(nested))).Concat(statement switch {
        IrDeclare declaration => [declaration.Local],
        IrAssign assignment => [assignment.Local],
        _ => Enumerable.Empty<IrLocal>()
      }).ToHashSet();
      return [.. Kept(statement, guards).Where(guard => !gone.Contains(guard.Local))];
    }

    /// <summary>A comparison of a variable that went down and up by so much at most.</summary>
    private static Guard Moved(Guard guard, int down, int up) {
      var by = guard.Op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual ? up : -down;
      return by == 0 ? guard : guard with { Bound = Plus(guard.Bound, by) };
    }

    private static IrBinary Plus(IrExpr bound, Int128 by) => new(IrBinaryOp.Add, bound.Type.IsInteger ? new IrConvert(IrType.F64, bound) : bound, Float(by));

    /// <summary>
    /// The comparisons of a condition with a variable that goes towards the bound by a constant in every pass, and is
    /// written nowhere else in the loop: by the step of a <c>for</c>, or by a statement of the body of a <c>while</c>
    /// nothing continues.
    /// </summary>
    private Loop Counted(IrExpr condition, IrBlock body, IrBlock? step) {
      var statements = IrBodies.Statements(body).ToList();
      if (step is null && statements.Any(statement => statement is IrContinue))
        return new([]);

      var written = Written(statements).Concat(step is null ? [] : Written(IrBodies.Statements(step))).Concat(Written(condition)).ToList();
      var courses = new List<Course>();
      foreach (var guard in this.Holding(condition, local => local.Type is { IsInteger: true, Bits: <= 32 } or { Kind: IrTypeKind.F64 }))
        foreach (var statement in (step ?? body).Statements)
          if (written.Count(local => local == guard.Local) == 1 && Stepped(statement) is var (local, by, down) && local == guard.Local && Constant(by) is { } amount) {
            var towards = guard.Op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual ? down ? -amount : amount : down ? amount : -amount;
            if (towards > 0)
              courses.Add(new(guard, this.Start(guard.Local), towards));
          }

      return new(courses);
    }

    /// <summary>What a variable holds where a loop begins: the value the statements in front of it wrote last, or any it may hold.</summary>
    private IrExpr Start(IrLocal local) => this._at.Block.Statements.Take(this._at.Index).LastOrDefault(statement => Written(IrBodies.Statements(new IrBlock([statement]))).Contains(local)) switch {
      IrDeclare { Initializer: { } first } declaration when declaration.Local == local => first,
      IrAssign assignment when assignment.Local == local => assignment.Value,
      _ => new IrLocalRef(local)
    };

    /// <summary>The variable a statement moves, by what, and whether down.</summary>
    private static (IrLocal Local, IrExpr By, bool Down)? Stepped(IrStmt statement) => statement switch {
      IrAssign { Value: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrLocalRef left } value } assignment when left.Local == assignment.Local && value.Type == assignment.Local.Type => (assignment.Local, value.Right, value.Op == IrBinaryOp.Subtract),
      IrAssign { Value: IrBinary { Op: IrBinaryOp.Add, Right: IrLocalRef right } value } assignment when right.Local == assignment.Local && value.Type == assignment.Local.Type => (assignment.Local, value.Left, false),
      IrExprStmt { Expression: IrStep { Target: IrLocalRef target } step } => (target.Local, One(target.Type), !step.Increment),
      _ => null
    };

    /// <summary>The whole number a constant is.</summary>
    private static Int128? Constant(IrExpr expression) => expression switch {
      IrConst { Type.IsInteger: true } constant => constant.Value,
      IrConst { Type.Kind: IrTypeKind.F64 } constant when BitConverter.Int64BitsToDouble(constant.Value) is var value && Math.Abs(value) < Limit && Math.Truncate(value) == value => (Int128)value,
      _ => null
    };

    // ---- The walk -------------------------------------------------------------------------------

    private IrBlock Block(IrBlock block, IReadOnlyList<Guard> guards) {
      var statements = new List<IrStmt>();
      var outside = new List<(IrLocal Local, int? Depth)>();
      foreach (var (index, statement) in block.Statements.Index()) {
        if (statement is IrDeclare { Local: var declared }) {
          outside.Add((declared, this._declared.TryGetValue(declared, out var depth) ? depth : null));
          this._declared[declared] = this._loops.Count;
        }

        this._at = (block, index);
        statements.Add(this.Statement(statement, guards));
        guards = this.Behind(statement, guards);
      }

      this._ending = guards;

      foreach (var (local, depth) in Enumerable.Reverse(outside))
        if (depth is { } earlier)
          this._declared[local] = earlier;
        else
          this._declared.Remove(local);

      return new IrBlock(statements);
    }

    private IrStmt Statement(IrStmt statement, IReadOnlyList<Guard> guards) {
      guards = Kept(statement, guards);
      switch (statement) {
        case IrBlock block:
          return this.Block(block, guards);
        case IrDeclare { Initializer: null } declaration:
          this.Writes(declaration.Local, new IrConst(declaration.Local.Type, 0), guards);
          return this._retyped.TryGetValue(declaration.Local, out var unset) ? new IrDeclare(unset, null) : statement;
        case IrDeclare { Initializer: { } first } declaration:
          return new IrDeclare(this._retyped.GetValueOrDefault(declaration.Local, declaration.Local), this.Value(declaration.Local, first, guards));
        case IrAssign assignment:
          return new IrAssign(this._retyped.GetValueOrDefault(assignment.Local, assignment.Local), this.Value(assignment.Local, assignment.Value, guards, Stepped(statement)));
        case IrExprStmt { Expression: IrStep { Target: IrLocalRef { Local: var stepped } } step } when this._writes.ContainsKey(stepped):
          var next = this.Value(stepped, new IrBinary(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, step.Target, One(stepped.Type)), guards, Stepped(statement));
          return this._retyped.TryGetValue(stepped, out var counter) ? new IrAssign(counter, next) : statement;
        case IrExprStmt { Expression: IrStep { Target: IrLocalRef { Type.IsInteger: true } } }:
          return statement;
        case IrIf choice:
          var passed = Joined(guards, this.Checked([choice.Condition], Written(choice.Condition)));
          return choice with {
            Condition = this.Expression(choice.Condition, guards),
            Then = this.Block(choice.Then, this.Behind(choice.Condition, passed)),
            Else = choice.Else is { } other ? this.Block(other, passed) : null
          };
        case IrReturn { Value: { Type.Kind: IrTypeKind.F64 } value }:
          if (this._callees is null)
            this._returns.Add(new(value, guards));
          return new IrReturn(this.Result is { } result ? this.Typed(value, result, guards) : this.Expression(value, guards));
        case IrStore store:
          return store with { Array = this.Expression(store.Array, guards), Index = this.Index(store.Array, store.Index, guards), Value = this.Expression(store.Value, guards) };
        case IrForEachSequence loop:
          this._pinned.Add(loop.Element);
          break;
        case IrForEachCollection loop:
          this._pinned.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrWhile loop:
          var passes = this.Counted(loop.Condition, loop.Body, null);
          return new IrWhile(this.Condition(loop.Condition, guards), this.Repeated(passes, loop.Body, [.. guards, .. this.Inside(loop.Condition, null)]));
        case IrFor loop:
          var counted = this.Counted(loop.Condition, loop.Body, loop.Step);
          var condition = this.Condition(loop.Condition, guards);
          var body = this.Repeated(counted, loop.Body, [.. guards, .. this.Inside(loop.Condition, null)]);
          // A pass that nothing continues goes through the end of the body.
          var ending = IrBodies.Statements(loop.Body).Any(inner => inner is IrContinue) ? [] : this._ending;
          return loop with {
            Condition = condition,
            Body = body,
            Step = this.Repeated(counted, loop.Step, Joined([.. guards, .. this.Inside(loop.Condition, loop.Body)], ending)),
            PerIteration = [.. loop.PerIteration.Select(local => this._retyped.GetValueOrDefault(local, local))]
          };
      }

      // Any other statement with blocks may be a loop.
      var once = statement is IrSwitch or IrTry || IrTree.Blocks(statement).Count == 0;
      return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => once ? this.Expression(expression, guards) : this.Condition(expression, guards))],
        [.. IrTree.Blocks(statement).Select(block => once ? this.Block(block, guards) : this.Repeated(_unknown, block, guards))]);
    }

    /// <summary>A block a loop repeats.</summary>
    private IrBlock Repeated(Loop loop, IrBlock block, IReadOnlyList<Guard> guards) {
      this._loops.Add(loop);
      var walked = this.Block(block, guards);
      this._loops.RemoveAt(this._loops.Count - 1);
      return walked;
    }

    /// <summary>The condition of a loop, which runs once more than its passes: what it writes is written any number of times.</summary>
    private IrExpr Condition(IrExpr condition, IReadOnlyList<Guard> guards) {
      this._loops.Add(_unknown);
      var walked = this.Expression(condition, guards);
      this._loops.RemoveAt(this._loops.Count - 1);
      return walked;
    }

    /// <summary>Notes a value written to a variable of the function, and the step it is.</summary>
    private void Writes(IrLocal local, IrExpr value, IReadOnlyList<Guard> guards, (IrLocal Local, IrExpr By, bool Down)? step = null) {
      if (this._callees is not null || !this._writes.TryGetValue(local, out var writes))
        return;

      var write = new Write(value, guards);
      writes.Add(write);
      if (step is var (_, by, down))
        this._strides[write] = new(by, down, guards, [.. this._loops.Skip(this._declared.GetValueOrDefault(local))]);
    }

    /// <summary>A value written to a variable, as the integer it is where the variable is one.</summary>
    private IrExpr Value(IrLocal local, IrExpr value, IReadOnlyList<Guard> guards, (IrLocal Local, IrExpr By, bool Down)? step = null) {
      this.Writes(local, value, guards, step);
      return this._retyped.TryGetValue(local, out var counter) ? this.Typed(value, counter.Type, guards) : this.Expression(value, guards);
    }

    /// <summary>A tree of whole numbers as an integer of the type that holds what it gives.</summary>
    private IrExpr Typed(IrExpr value, IrType type, IReadOnlyList<Guard> guards) {
      var computed = type == IrType.I32 ? this.Computed(value, guards) : IrType.I64;
      var whole = this.Integer(value, computed, guards);
      return computed == type ? whole : new IrConvert(type, whole);
    }

    private IrExpr Expression(IrExpr expression, IReadOnlyList<Guard> guards) {
      if (expression is IrConvert { Type.IsInteger: true, Operand: { Type.Kind: IrTypeKind.F64 } number })
        this._converted.Add(new(number, guards));
      else if (expression is IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } wrapped] })
        this._converted.Add(new(wrapped, guards));
      else if (expression is IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left: { Type.Kind: IrTypeKind.F64 } one, Right: var other } && IsInteger(one) != IsInteger(other))
        this._compared.Add(new(IsInteger(one) ? other : one, guards));

      if (expression is IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left.Type.Kind: IrTypeKind.F64 } tested)
        this._tested.AddRange([tested.Left, tested.Right]);

      static bool IsInteger(IrExpr side) => side is IrConvert { Operand.Type: { IsInteger: true, Bits: <= 32 } };

      if (this.Called(expression, guards) is { } called)
        return called.Type == expression.Type ? called : new IrConvert(expression.Type, called);

      switch (expression) {
        case IrLocalRef reference when this._retyped.TryGetValue(reference.Local, out var local):
          // Where the condition keeps it inside, an i64 is the i32 IrIntegralFloats takes as a leaf.
          IrExpr held = new IrLocalRef(local) { Origins = reference.Origins };
          if (local.Type != IrType.I32 && this.Of(reference, Conditions(guards)) is { Fits: true })
            held = new IrConvert(IrType.I32, held);
          return new IrConvert(IrType.F64, held);
        case IrStep { Target: IrLocalRef { Local: var stepped } } step when this._writes.ContainsKey(stepped):
          // What holds in the whole statement is one more than what holds in front of the last step.
          this.Writes(stepped, new IrBinary(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, step.Target, One(stepped.Type)), [.. guards.Select(guard => guard.Local == stepped ? Moved(guard, step.Increment ? 0 : -1, step.Increment ? -1 : 0) : guard)], (stepped, One(stepped.Type), !step.Increment));
          return this._retyped.TryGetValue(stepped, out var whole) ? new IrConvert(IrType.F64, On(step, whole)) : expression;
        case IrStep { Target: IrLocalRef stepped }:
          this._pinned.Add(stepped.Local);
          return expression;
        case IrBind bind when this._writes.ContainsKey(bind.Local):
          var bound = this.Value(bind.Local, bind.Value, guards);
          return this._retyped.TryGetValue(bind.Local, out var kept) ? new IrConvert(IrType.F64, new IrBind(kept, bound)) : bind with { Value = bound };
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
          return this.Tested(both, guards) ?? both with { Left = this.Expression(both.Left, guards), Right = this.Expression(both.Right, this.Behind(both.Left, guards, both.Right)) };
        case IrConditional choice:
          return IrTree.With(choice, [this.Expression(choice.Condition, guards), this.Expression(choice.WhenTrue, this.Behind(choice.Condition, guards, choice.WhenTrue)), this.Expression(choice.WhenFalse, guards)]);
        case IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var position] } element:
          return IrTree.With(element, [this.Expression(list, guards), this.Index(list, position, guards)]);
        case IrArrayLoad load:
          return IrTree.With(load, [this.Expression(load.Array, guards), this.Index(load.Array, load.Index, guards)]);
        case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when this._callees is not null && this.Multiplied(comparison, guards) is { } products:
          return this.Expression(products, guards);
        case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when this._callees is not null && this.Of(comparison.Left, guards) is { } left && this.Of(comparison.Right, guards) is { } right:
          if (Decided(comparison.Op, left, right) is { } answer && this.Idle(comparison.Left, guards) && this.Idle(comparison.Right, guards))
            return new IrConst(IrType.Bool, answer ? 1 : 0);
          if (comparison.Left.Type.IsInteger || !this.Reads(guards, comparison.Left, comparison.Right))
            break;

          var type = this.Computed(comparison.Left, guards) == IrType.I32 ? this.Computed(comparison.Right, guards) : IrType.I64;
          var (first, second) = (this.Integer(comparison.Left, type, guards), this.Integer(comparison.Right, type, guards));
          // trunc(i) == i, as an index is asked for being a whole number.
          return first.Equals(second) && this.Idle(comparison.Left, guards)
            ? new IrConst(IrType.Bool, comparison.Op is IrBinaryOp.Equal or IrBinaryOp.LessOrEqual or IrBinaryOp.GreaterOrEqual ? 1 : 0)
            : comparison with { Left = first, Right = second };
        case IrConvert { Type: { IsInteger: true, Bits: <= 32 }, Operand: { Type.Kind: IrTypeKind.F64 } operand } conversion when (this.IsConstant(operand) || this.Reads(guards, operand)) && this.Of(operand, guards) is not null && !this.IsLeft(conversion, guards):
          if (this.Fits(conversion, guards))
            return this.Converted(operand, conversion.Type, IrConversion.Wrap, guards);
          return conversion.Contract == IrConversion.Saturate ? this.Saturated(operand, conversion.Type, guards) : this.Converted(operand, conversion.Type, conversion.Contract, guards);
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } operand] } when (this.IsConstant(operand) || this.Reads(guards, operand)) && this.Of(operand, guards) is not null:
          return this.Converted(operand, expression.Type, IrConversion.Wrap, guards);
      }

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(operand => this.Expression(operand, guards))]);
    }

    /// <summary>
    /// A comparison of a whole number with a quotient by a positive constant as one with its dividend: <c>i * 4 &lt; n</c> for
    /// <c>i &lt; n / 4</c>. <see langword="null"/> for any other comparison, and where a double may take the two for equal.
    /// </summary>
    private IrBinary? Multiplied(IrBinary comparison, IReadOnlyList<Guard> guards) {
      if (comparison.Right is IrBinary { Op: IrBinaryOp.Divide } right && Product(comparison.Left, right) is { } left)
        return comparison with { Left = left, Right = right.Left };

      return comparison.Left is IrBinary { Op: IrBinaryOp.Divide } quotient && Product(comparison.Right, quotient) is { } other ? comparison with { Left = quotient.Left, Right = other } : null;

      IrBinary? Product(IrExpr number, IrBinary quotient)
        => this.Divisor(quotient) is { } by && this.Reads(guards, number, quotient.Left) && this.Of(quotient.Left, guards) is { IsNone: false } dividend && this.Of(number, guards) is { IsNone: false } whole
          && Int128.Max(Int128.Max(-dividend.Low, dividend.High), by * Int128.Max(-whole.Low, whole.High)) < Exact
          ? new(IrBinaryOp.Multiply, number, quotient.Right) : null;
    }

    /// <summary>The test of an index as a comparison of integers, <c>i &lt; length &amp;&amp; i &gt;= 0</c>; <see langword="null"/> where it is no such test of whole numbers.</summary>
    private IrBinary? Tested(IrBinary condition, IReadOnlyList<Guard> guards) {
      if (this._callees is null || this.IndexTest(condition) is not var (length, index, computed) || !this.Reads(guards, index) || this.Of(computed, guards) is not { IsNone: false } interval || (computed is not IrBind && !this.Idle(index, guards)))
        return null;

      var type = this.Wide(index) ? IrType.I64 : this.Computed(computed, guards);
      var whole = this.Integer(computed, type, guards);
      var counted = this.Expression(length, guards);
      if (type != counted.Type)
        counted = new IrConvert(type, counted);

      // The length first: what it does, or a trap of it, does not depend on the index. An index that writes a variable stays behind it.
      var below = computed is IrBind ? new IrBinary(IrBinaryOp.Greater, counted, whole) : new IrBinary(IrBinaryOp.Less, whole, counted);
      return interval.Low >= 0 ? below : new IrBinary(IrBinaryOp.LogicalAnd, below, new IrBinary(IrBinaryOp.GreaterOrEqual, this.Integer(index, type, guards), new IrConst(type, 0)));
    }

    /// <summary>Whether a tree reads an integer of 64 bits.</summary>
    private bool Wide(IrExpr tree) => Leaves(tree).Any(local => this._retyped[local].Type == IrType.I64) || Made(tree).Any(call => this._callees!(Site.Of(call, [])!)!.Result == IrType.I64);

    /// <summary>
    /// The index of an array. One computed with 64 bits that fits an <c>i32</c> is written in the form the emitter
    /// takes as it is, since Go indexes with any integer: <c>a[i + 2]</c>, not <c>a[int32(i + 2)]</c>. Of references and
    /// strings the emitter looks for what it knows of an element by the index, which stays a conversion there.
    /// </summary>
    private IrExpr Index(IrExpr array, IrExpr index, IReadOnlyList<Guard> guards) {
      if (array.Type.Element is not ({ IsInteger: true } or { IsFloat: true }) || index is not IrConvert { Operand: { Type.Kind: IrTypeKind.F64 } operand } conversion || conversion.Type != IrType.I32 || !this.Reads(guards, operand)
          || !this.Wide(operand) || !this.Fits(conversion, guards))
        return this.Expression(index, guards);

      var whole = this.Integer(operand, IrType.I64, guards);
      return new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.Clamp, IrType.I64, [whole, new IrConst(IrType.I64, -1), new IrConst(IrType.I64, int.MaxValue)]));
    }

    /// <summary>A step of the integer a variable became.</summary>
    private static IrStep On(IrStep step, IrLocal local) => new(new IrLocalRef(local), step.Increment, step.Postfix, step.Trap) { Origins = step.Origins };

    /// <summary>Whether trees read variables and results that were floats and are integers, and no others.</summary>
    private bool Reads(IReadOnlyList<Guard> guards, params IrExpr[] trees) {
      if (this._callees is null)
        return false;

      var (locals, calls) = (trees.SelectMany(Leaves).ToList(), trees.SelectMany(Made).ToList());
      return (locals.Count + calls.Count > 0 || trees.Any(this.Counts)) && locals.All(this._retyped.ContainsKey) && calls.All(call => Site.Of(call, guards) is { } site && this._callees(site) is { Result: not null });
    }

    /// <summary>A tree of whole numbers converted to an integer type.</summary>
    private IrExpr Converted(IrExpr tree, IrType type, IrConversion contract, IReadOnlyList<Guard> guards) {
      var whole = this.Integer(tree, this.Computed(tree, guards), guards);
      return whole.Type == type ? whole : new IrConvert(type, whole, contract);
    }

    /// <summary>A tree of whole numbers as an integer type, the nearest number of the type where it does not hold them: <c>int32(min(n, 2147483647))</c>.</summary>
    private IrExpr Saturated(IrExpr tree, IrType type, IReadOnlyList<Guard> guards) {
      var (held, range) = (this.Of(tree, guards)!.Value, Values(type));
      if (held.Low == held.High && (this.IsConstant(tree) || this.Idle(tree, guards)))
        return new IrConst(type, (long)(held.Low < range.Low ? range.Low : range.High));

      var whole = this.Integer(tree, IrType.I64, guards);
      if (held.High > range.High)
        whole = new IrIntrinsic(IrIntrinsicOp.Min, IrType.I64, [whole, new IrConst(IrType.I64, (long)range.High)]);
      if (held.Low < range.Low)
        whole = new IrIntrinsic(IrIntrinsicOp.Max, IrType.I64, [whole, new IrConst(IrType.I64, (long)range.Low)]);
      return new IrConvert(type, whole);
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
    private IrType Computed(IrExpr expression, IReadOnlyList<Guard> guards) {
      guards = Conditions(guards);
      return this.Of(expression, guards) is { Fits: true } && (this.Quotient(expression, guards) is var (dividend, _) ? this.Computed(dividend, guards) == IrType.I32
        : this.Parts(expression, guards).All(part => this.Computed(part.Tree, part.Guards) == IrType.I32)) ? IrType.I32 : IrType.I64;
    }

    /// <summary>A tree of whole numbers as the same operations on integers of a type.</summary>
    private IrExpr Integer(IrExpr expression, IrType type, IReadOnlyList<Guard> guards) {
      IrExpr Typed(IrExpr value) => value.Type == type ? value : new IrConvert(type, value);
      return expression switch {
        // A constant of the module keeps its name where the integers compute with it: i * WORDS.
        _ when GoFloatCounters.Number(expression, constants) is { } value
          && (expression is not (IrConvert or IrBinary) || !IrTree.Nodes(expression).Any(node => node is IrConstRef) || (expression is IrBinary whole && (this.Of(whole.Left, guards) is null || this.Of(whole.Right, guards) is null)))
          => new IrConst(type, (long)value),
        IrConvert conversion => Typed(this.Expression(conversion.Operand, guards)),
        IrLocalRef reference => Typed(new IrLocalRef(this._retyped[reference.Local]) { Origins = reference.Origins }),
        IrBind bind when this._retyped[bind.Local] is var kept => Typed(new IrBind(kept, this.Typed(bind.Value, kept.Type, guards))),
        IrCall or IrMethodCall => Typed(this.Called(expression, guards)!),
        IrIntrinsic when this.Quotient(expression, guards) is var (dividend, by) => (this.Of(dividend, guards)!.Value.Low < 0
          ? new IrBinary(IrBinaryOp.ShiftRight, this.Integer(dividend, type, guards), new IrConst(IrType.I32, (long)Int128.Log2(by)))
          : new IrBinary(IrBinaryOp.Divide, this.Integer(dividend, type, guards), new IrConst(type, (long)by))) with { Origins = expression.Origins },
        IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max } chosen => new IrIntrinsic(chosen.Op, type, [.. chosen.Arguments.Select(argument => this.Integer(argument, type, guards))]) { Origins = expression.Origins },
        IrIntrinsic { Arguments: [var rounded] } => this.Integer(rounded, type, guards),
        IrConditional choice => new IrConditional(this.Expression(choice.Condition, guards), this.Integer(choice.WhenTrue, type, this.Behind(choice.Condition, guards, choice.WhenTrue)), this.Integer(choice.WhenFalse, type, guards)) { Origins = expression.Origins },
        IrStep step => Typed(On(step, this._retyped[((IrLocalRef)step.Target).Local])),
        _ => new IrBinary(((IrBinary)expression).Op, this.Integer(((IrBinary)expression).Left, type, guards), this.Integer(((IrBinary)expression).Right, type, guards)) { Origins = expression.Origins }
      };
    }

  }

}
