using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Core.Optimize.Target;

/// <summary>
/// The part of O0030 that reads conditions (#3593): an <c>f64</c> variable that the conditions around its writes
/// bound, such as <c>offset</c> in <c>while (offset &lt; data.length) … data[offset++]</c>, holds the whole numbers of
/// an interval and becomes an <c>i32</c> or <c>i64</c>; the conversions and comparisons that read it are computed on
/// integers. <see cref="IntegralFloatNarrowing"/>, which runs behind it, takes the trees without such a variable.
/// Converted from the pass of the JVM backend (#3198) for every backend whose integers have 32 and 64 bits.
/// <para>
/// The intervals follow the statements: each point of a function has one for every variable known there, a
/// comparison narrows it in the branch it chooses, and the one at the head of a loop is a fixed point, widened
/// and then narrowed as far as another pass confirms. An interval holds whole numbers and no negative zero.
/// Inside <c>±2^53</c> a double holds each of them exactly, so no operation on doubles rounded.
/// </para>
/// </summary>
public static partial class FloatCounters {

  /// <summary>The most expressions the search for the fixed points visits in a function; behind it a loop knows nothing of its variables.</summary>
  private const int Budget = 200_000;

  /// <summary>How often a function is rebuilt to find the variables that are only compared; behind the last time they all stay doubles.</summary>
  private const int Attempts = 4;

  /// <summary>The module with those variables made integers when the options let O0030 run; the module itself otherwise.</summary>
  /// <param name="module">The module, its alternatives selected.</param>
  /// <param name="passes">Which passes run; <see cref="TargetPassOptions.Default"/> when <see langword="null"/>.</param>
  /// <param name="calls">Whether the parameters and results of the functions only the module calls become integers too (#3957).</param>
  /// <param name="fields">With <paramref name="calls"/>, the names of the fields of numbers nobody but the module writes, whose values are found as well (#3987).</param>
  /// <param name="objects">With <paramref name="fields"/>, the objects only the module makes for itself (#4244); none when <see langword="null"/>.</param>
  /// <returns>The module rebuilt, or itself where no function has one.</returns>
  public static IrModule Run(IrModule module, TargetPassOptions? passes = null, bool calls = false, IReadOnlySet<string>? fields = null, OwnObjects? objects = null) {
    ArgumentNullException.ThrowIfNull(module);
    passes ??= TargetPassOptions.Default;
    if (passes.Level == OptimizationLevel.None || passes.Disabled.Contains(IntegralFloatNarrowing.Entry.Id))
      return module;

    var functions = (calls ? Calls.Of(module, fields, objects ?? OwnObjects.None)?.Lowered() : null) ?? [.. module.Functions.Select(Lowered)];
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  private static IrFunction Lowered(IrFunction function) {
    if (!function.Locals.Any(local => local.Type == IrType.F64))
      return function;

    var uses = new Uses(function.Body);
    var search = new Walk(uses, _none);
    search.Body(function.Body);
    var lowering = new Lowering(function, uses, search, search.ConvertedLocals, search.ComparedLocals, null);
    while (!lowering.Attempt()) { }
    return lowering.Result;
  }

  private static readonly Dictionary<IrLocal, (IrLocal Integer, Interval Range)> _none = [];

  /// <summary>One function whose variables become integers: the ones a conversion reads, and those only compared as long as that costs none.</summary>
  private sealed class Lowering {

    private readonly IrFunction _function;
    private readonly Uses _uses;
    private readonly Calls? _calls;
    private readonly Dictionary<IrLocal, (IrLocal Integer, Interval Range)> _retyped = [];

    /// <summary>Those that no conversion reads, but whose integers cost none either: they are only compared, or copied to one of their kind (#3905).</summary>
    private readonly HashSet<IrLocal> _compared;

    private int _attempts;

    /// <param name="function">The function.</param>
    /// <param name="uses">What it does with its variables.</param>
    /// <param name="search">The walk that found the values.</param>
    /// <param name="converted">The variables a conversion reads.</param>
    /// <param name="compared">The variables a comparison reads.</param>
    /// <param name="calls">What is known of the calls of the module, if they are followed.</param>
    public Lowering(IrFunction function, Uses uses, Walk search, IReadOnlySet<IrLocal> converted, IReadOnlySet<IrLocal> compared, Calls? calls) {
      (this._function, this._uses, this._calls, this.Result) = (function, uses, calls, function);
      var names = function.Locals.Concat(function.Parameters).ToLookup(local => local.Name, local => local.Type, StringComparer.Ordinal);
      var taken = names.Select(name => name.Key).ToHashSet(StringComparer.Ordinal);
      var parameters = function.Parameters.ToHashSet();
      var isOwn = calls?.IsOwn(function.Name) == true;
      var floats = function.Locals.Where(local => !parameters.Contains(local)).Concat(isOwn ? function.Parameters : []).Where(local => local.Type == IrType.F64 && !local.IsReference && !uses.Placed.Contains(local)).Distinct().ToList();
      // A name says nothing of a variable that other code does not see: beside an integer of the same name it gets one of its own (#3956).
      bool Retype(IrLocal local) => search.Written.GetValueOrDefault(local) is { IsExact: true } range && !this._retyped.ContainsKey(local)
        && this._retyped.TryAdd(local, (new IrLocal(names[local.Name].Contains(range.Storage) ? IrPassSupport.Fresh(local.Name, taken) : local.Name, range.Storage), range));
      foreach (var local in floats.Where(converted.Contains))
        Retype(local);
      this._compared = floats.Where(compared.Contains).Where(Retype).ToHashSet();
    }

    /// <summary>The function with its integers, as the last attempt left it.</summary>
    public IrFunction Result { get; private set; }

    /// <summary>The integer a variable has become; <see langword="null"/> for one that stays what it is.</summary>
    public IrType? TypeOf(IrLocal local) => this._retyped.TryGetValue(local, out var integer) ? integer.Integer.Type : null;

    /// <summary>Rebuilds the function. Whether that is the end: no variable went back to a double because its integer cost a conversion.</summary>
    public bool Attempt() {
      if (this._retyped.Count == 0 && this._calls?.HasIntegers(this._function) != true) {
        this.Result = this._function;
        return true;
      }

      var walk = new Walk(this._uses, this._retyped, this._calls, this._function);
      var body = walk.Body(this._function.Body);
      this.Result = this._function with {
        ReturnType = this._calls?.ResultOf(this._function.Name) ?? this._function.ReturnType,
        Parameters = [.. this._function.Parameters.Select(this.Renamed)],
        Locals = [.. this._function.Locals.Select(this.Renamed)],
        Body = body
      };
      var forced = walk.Forced.Union(Floats(body, this._retyped)).ToList();
      this._calls?.Cost(forced.Concat(Calls.Floats(body)));
      return !this.Drop(forced);
    }

    private IrLocal Renamed(IrLocal local) => this._retyped.TryGetValue(local, out var integer) ? integer.Integer : local;

    /// <summary>Makes those variables doubles again that are only compared; behind the last attempt all of them.</summary>
    /// <param name="forced">Variables whose integers cost a conversion.</param>
    /// <returns>Whether there was one.</returns>
    public bool Drop(IEnumerable<IrLocal> forced) {
      var dear = this._compared.Intersect(forced).ToList();
      if (dear.Count == 0)
        return false;

      if (++this._attempts == Attempts)
        dear = [.. this._compared];
      this._compared.ExceptWith(dear);
      foreach (var local in dear)
        this._retyped.Remove(local);
      return true;
    }

  }

  /// <summary>The variables made integers that are made a double again where they are read.</summary>
  private static IEnumerable<IrLocal> Floats(IrBlock body, Dictionary<IrLocal, (IrLocal Integer, Interval Range)> retyped) {
    var read = IrTree.Nodes(body).OfType<IrConvert>().Where(convert => convert.Type == IrType.F64)
      .Select(convert => convert.Operand is IrConvert { Operand: var wide } ? wide : convert.Operand)
      .Select(operand => operand switch {
        IrLocalRef reference => reference.Local,
        IrStep { Target: IrLocalRef target } => target.Local,
        IrBind bind => bind.Local,
        _ => null
      }).ToHashSet();
    return retyped.Where(pair => read.Contains(pair.Value.Integer)).Select(pair => pair.Key);
  }

  /// <summary>The whole numbers from one to another, without a negative zero; one end may be open.</summary>
  internal readonly record struct Interval(Int128 Low, Int128 High) {

    /// <summary>One less than what divides the values, so that an interval that says nothing of it needs no word of it.</summary>
    private readonly Int128 _divisor;

    /// <summary>A number that divides each of the values (#3987): 8 for one of 16, 24 and 32. That of a single value is the value, and 0 is divided by all.</summary>
    public Int128 Divisor {
      get => this.Low == this.High ? Int128.Abs(this.Low) : this._divisor + 1;
      init => this._divisor = this.Low == this.High ? 0 : value - 1;
    }

    private static readonly Int128 Open = Int128.One << 120;

    /// <summary>From here on a double skips integers.</summary>
    private static readonly Int128 Limit = Int128.One << 53;

    /// <summary>The ends a growing interval goes to before it is open: every index, a step behind the last one, and more; behind 2^52 a step may still be exact.</summary>
    private static readonly Int128[] _ends = [int.MaxValue, (Int128.One << 31) + (1 << 20), Int128.One << 40, Int128.One << 52, Open];

    /// <summary>What a condition that is no whole number's leaves: everything.</summary>
    public static Interval All { get; } = new(-Open, Open);

    /// <summary>The lengths of arrays, strings and lists.</summary>
    public static Interval Length { get; } = new(0, int.MaxValue);

    /// <summary>The indices of their elements.</summary>
    public static Interval Index { get; } = new(0, int.MaxValue - 1);

    /// <summary>Whether a double holds each value exactly.</summary>
    public bool IsExact => this.Low > -Limit && this.High < Limit;

    /// <summary>The integer type that holds each value of an exact interval.</summary>
    public IrType Storage => this.IsIn(IrType.I32) ? IrType.I32 : IrType.I64;

    public static Interval Of(IrType type) => new(IrOperators.Minimum(type), IrOperators.Maximum(type));

    public bool IsIn(IrType type) => this.IsIn(Of(type));

    public bool IsIn(Interval other) => this.Low >= other.Low && this.High <= other.High && Common(this.Divisor, other.Divisor) == other.Divisor;

    public Interval With(Interval other) => new(Int128.Min(this.Low, other.Low), Int128.Max(this.High, other.High)) { Divisor = Common(this.Divisor, other.Divisor) };

    /// <summary>The largest number that divides two.</summary>
    private static Int128 Common(Int128 left, Int128 right) {
      while (right != 0)
        (left, right) = (right, left % right);
      return left;
    }

    /// <summary>The smaller ones of two numbers.</summary>
    public Interval Least(Interval other) => new(Int128.Min(this.Low, other.Low), Int128.Min(this.High, other.High)) { Divisor = Common(this.Divisor, other.Divisor) };

    /// <summary>The larger ones of two numbers.</summary>
    public Interval Most(Interval other) => new(Int128.Max(this.Low, other.Low), Int128.Max(this.High, other.High)) { Divisor = Common(this.Divisor, other.Divisor) };

    /// <summary>What both hold; <see langword="null"/> for nothing.</summary>
    public Interval? And(Interval other) => new Interval(Int128.Max(this.Low, other.Low), Int128.Min(this.High, other.High)) { Divisor = Int128.Max(this.Divisor, other.Divisor) } is var both && both.Low <= both.High ? both : null;

    /// <summary>The interval, or the one of a type where some value lies outside it.</summary>
    public Interval Wrapped(IrType type) => this.IsIn(type) ? this : Of(type);

    /// <summary>An interval that holds this one and a further one, and that grows only a few times.</summary>
    public Interval Widened(Interval other) => new(
      other.Low >= this.Low ? this.Low : -_ends.First(end => -end <= other.Low),
      other.High <= this.High ? this.High : _ends.First(end => end >= other.High)) { Divisor = Common(this.Divisor, other.Divisor) };

    /// <summary>The values the doubles nearest to these are: those a double rounds have no bound.</summary>
    public Interval Rounded() => this.IsExact ? this : new(this.Low <= -Limit ? -Open : this.Low, this.High >= Limit ? Open : this.High);

    /// <summary>The values <c>x</c> with <c>x op y</c> for some <c>y</c> of this interval.</summary>
    public Interval Bound(IrBinaryOp op, Interval current) => op switch {
      IrBinaryOp.Less => new(-Open, Shifted(this.High, -1)),
      IrBinaryOp.LessOrEqual => new(-Open, this.High),
      IrBinaryOp.Greater => new(Shifted(this.Low, 1), Open),
      IrBinaryOp.GreaterOrEqual => new(this.Low, Open),
      IrBinaryOp.Equal => this,
      // Another value than one: only an end of the interval can go.
      _ when this.Low != this.High => All,
      _ => new(current.Low == this.Low ? current.Low + 1 : -Open, current.High == this.High ? current.High - 1 : Open)
    };

    private static Int128 Shifted(Int128 end, Int128 by) => Int128.Abs(end) >= Open ? end : end + by;

    public static Interval operator +(Interval left, Interval right) => new(Sum(left.Low, right.Low), Sum(left.High, right.High)) { Divisor = Common(left.Divisor, right.Divisor) };

    public static Interval operator -(Interval left, Interval right) => left + -right;

    public static Interval operator -(Interval value) => new(-value.High, -value.Low) { Divisor = value.Divisor };

    /// <summary>The products; everything where a factor is too large for them.</summary>
    public static Interval operator *(Interval left, Interval right) {
      if (!left.IsExact || !right.IsExact)
        return All;

      Int128[] products = [left.Low * right.Low, left.Low * right.High, left.High * right.Low, left.High * right.High];
      return new(products.Min(), products.Max()) { Divisor = left.Divisor * right.Divisor };
    }

    /// <summary>The quotients by a number above zero that divides each value; <see langword="null"/> where it is no such number.</summary>
    public static Interval? operator /(Interval left, Interval right)
      => left.IsExact && right.Low == right.High && right.Low > 0 && left.Divisor % right.Low == 0 ? new(left.Low / right.Low, left.High / right.Low) { Divisor = left.Divisor / right.Low } : null;

    /// <summary>The remainders of a dividend and a divisor that is not zero: smaller than the divisor, with the sign of the dividend.</summary>
    public static Interval operator %(Interval left, Interval right) {
      var most = Int128.Max(Int128.Abs(right.Low), Int128.Abs(right.High)) - 1;
      return new(left.Low >= 0 ? 0 : Int128.Max(left.Low, -most), left.High <= 0 ? 0 : Int128.Min(left.High, most)) { Divisor = Common(left.Divisor, right.Divisor) };
    }

    private static Int128 Sum(Int128 left, Int128 right) => Int128.Abs(left) >= Open ? left : Shifted(right, left);

  }

  /// <summary>What a function does with its variables, wherever it does it.</summary>
  private sealed class Uses {

    /// <summary>The variables something else than a declaration, an assignment, a binding or a step may write, or a closure sees.</summary>
    public HashSet<IrLocal> Placed { get; } = [];

    /// <summary>The variables that some write adds something to, or takes it away.</summary>
    public HashSet<IrLocal> Stepped { get; } = [];

    /// <summary>The variables each block writes, the blocks and expressions inside it included.</summary>
    private readonly Dictionary<IrBlock, HashSet<IrLocal>> _written = new(ReferenceEqualityComparer.Instance);

    public Uses(IrBlock body) => this.Visit(body, []);

    public IEnumerable<IrLocal> Written(IEnumerable<IrBlock> blocks) => blocks.SelectMany(block => this._written[block]);

    private void Visit(IrBlock block, HashSet<IrLocal> outer) {
      var written = this._written[block] = [];
      foreach (var statement in block.Statements) {
        switch (statement) {
          case IrDeclare declare:
            written.Add(declare.Local);
            break;
          case IrAssign assign:
            written.Add(assign.Local);
            this.Stepping(assign.Local, assign.Value);
            break;
          case IrForEachCollection loop:
            this.Placed.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
            break;
          case IrForEachSequence loop:
            this.Placed.Add(loop.Element);
            break;
        }

        foreach (var expression in IrTree.Expressions(statement))
          this.Visit(expression, written);
        foreach (var inner in IrTree.Blocks(statement))
          this.Visit(inner, written);
      }

      outer.UnionWith(written);
    }

    private void Stepping(IrLocal local, IrExpr value) {
      while (value is IrConvert or IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 })
        value = IrTree.Operands(value)[0];
      if (value is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked or IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked } sum && IrTree.Nodes(sum).Any(node => node is IrLocalRef reference && reference.Local == local))
        this.Stepped.Add(local);
    }

    private void Visit(IrExpr expression, HashSet<IrLocal> written) {
      switch (expression) {
        case IrStep { Target: IrLocalRef target }:
          written.Add(target.Local);
          this.Stepped.Add(target.Local);
          break;
        case IrBind bind:
          written.Add(bind.Local);
          this.Stepping(bind.Local, bind.Value);
          break;
        case IrRef { Place: IrLocalRef place }:
          this.Placed.Add(place.Local);
          break;
        case IrIntrinsic intrinsic when IrPointers.IsPointerOperation(intrinsic.Op):
          this.Placed.UnionWith(intrinsic.Arguments.OfType<IrLocalRef>().Select(argument => argument.Local));
          break;
        case IrLambda lambda:
          this.Placed.UnionWith(lambda.Captures);
          this.Placed.UnionWith(lambda.Locals);
          this.Placed.UnionWith(lambda.Parameters);
          break;
        case IrBlockValue value:
          this.Visit(value.Body, written);
          break;
      }

      foreach (var operand in IrTree.Operands(expression))
        this.Visit(operand, written);
    }

  }

  /// <summary>An expression visited.</summary>
  /// <param name="Expression">The expression rebuilt, of the type it had.</param>
  /// <param name="Range">Its values; <see langword="null"/> where it may be something else than a whole number.</param>
  /// <param name="Whole">An integer expression of the same value, where the range of an <c>f64</c> is exact and there is one.</param>
  /// <param name="Counts">Whether <paramref name="Whole"/> reads a variable made an integer.</param>
  private readonly record struct Visited(IrExpr Expression, Interval? Range, IrExpr? Whole = null, bool Counts = false);

  /// <summary>What <c>break</c> and <c>continue</c> bring out of a loop or a switch, or a <c>finally</c> they pass.</summary>
  private sealed class Frame {

    public bool IsLoop { get; init; }

    /// <summary>What the <c>finally</c> writes, when the frame is one.</summary>
    public IReadOnlyList<IrLocal>? Finally { get; init; }

    public ImmutableDictionary<IrLocal, Interval>? Broken { get; set; }

    public ImmutableDictionary<IrLocal, Interval>? Continued { get; set; }

  }

  /// <summary>
  /// One walk over a function in the order it runs. It collects the intervals written to the variables, and rebuilds
  /// the function with some of them made integers.
  /// </summary>
  private sealed partial class Walk(Uses uses, IReadOnlyDictionary<IrLocal, (IrLocal Integer, Interval Range)> retyped, Calls? calls = null, IrFunction? function = null) {

    private static readonly ImmutableDictionary<IrLocal, Interval> _nothing = ImmutableDictionary<IrLocal, Interval>.Empty;

    /// <summary>The intervals written to each variable; <see langword="null"/> where one is unknown.</summary>
    public Dictionary<IrLocal, Interval?> Written { get; } = [];

    /// <summary>The variables made integers that take a double somewhere, which is converted there.</summary>
    public HashSet<IrLocal> Forced { get; } = [];

    /// <summary>The variables a conversion to an integer reads.</summary>
    private readonly HashSet<IrLocal> _converted = [];

    /// <summary>The variables a comparison reads.</summary>
    private readonly HashSet<IrLocal> _compared = [];

    /// <summary>The variables whose values a variable takes, or that it is compared with.</summary>
    private readonly HashSet<(IrLocal Reader, IrLocal Read)> _links = [];

    private readonly List<Frame> _frames = [];

    /// <summary>The intervals known here; <see langword="null"/> where the function never gets to.</summary>
    private ImmutableDictionary<IrLocal, Interval>? _state = _nothing;

    /// <summary>Whether a fixed point is still looked for, so that what is seen need not be true.</summary>
    private bool _searching;

    private int _visits;

    /// <summary>Whether the values of an operand that was visited are asked for.</summary>
    private bool _asks;

    public IrBlock Body(IrBlock body) {
      this.Enter();
      var walked = this.Block(body);
      this.Returns |= this._state is not null;
      return walked;
    }

    /// <summary>The variables that a conversion to an integer reads, those they are computed from or compared with included.</summary>
    public IReadOnlySet<IrLocal> ConvertedLocals => this.Reached(this._converted);

    /// <summary>The variables that a comparison reads, those they are computed from included.</summary>
    public IReadOnlySet<IrLocal> ComparedLocals => this.Reached(this._compared);

    private HashSet<IrLocal> Reached(IEnumerable<IrLocal> from) {
      var found = new HashSet<IrLocal>(from);
      while (true) {
        var more = this._links.Where(link => found.Contains(link.Reader)).Select(link => link.Read).Except(found).ToList();
        if (more.Count == 0)
          return found;
        found.UnionWith(more);
      }
    }

    private static ImmutableDictionary<IrLocal, Interval>? Join(ImmutableDictionary<IrLocal, Interval>? left, ImmutableDictionary<IrLocal, Interval>? right)
      => left is null ? right
        : right is null || ReferenceEquals(left, right) ? left
        : left.RemoveRange(left.Keys.Where(local => !right.ContainsKey(local))).SetItems(left.Where(pair => right.ContainsKey(pair.Key)).Select(pair => KeyValuePair.Create(pair.Key, pair.Value.With(right[pair.Key]))));

    /// <summary>Whether everything one state allows, another one allows too.</summary>
    private static bool IsIn(ImmutableDictionary<IrLocal, Interval> inner, ImmutableDictionary<IrLocal, Interval> outer)
      => outer.All(pair => inner.TryGetValue(pair.Key, out var range) && range.IsIn(pair.Value));

    // The statements.

    private IrBlock Block(IrBlock block) => new(block.Statements.Select(this.Statement).ToList()) { Origins = block.Origins };

    private IrStmt Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock block:
          return this.Block(block);
        case IrDeclare { Initializer: null } declare:
          this.Write(declare.Local, new Interval(0, 0));
          this._state = this._state?.Remove(declare.Local);
          return declare with { Local = this.Renamed(declare.Local) };
        case IrDeclare declare:
          return declare with { Local = this.Renamed(declare.Local), Initializer = this.Assigned(declare.Local, declare.Initializer) };
        case IrAssign assign:
          return assign with { Local = this.Renamed(assign.Local), Value = this.Assigned(assign.Local, assign.Value) };
        case IrExprStmt { Expression: IrStep step } discarded: {
          // Nobody reads what the step gives, so it need not be a double.
          var value = this.Visit(step);
          return discarded with { Expression = value.Whole ?? value.Expression };
        }
        case IrIf choice:
          return this.If(choice);
        case IrWhile loop: {
          var (condition, bodies) = this.Loop(loop.Condition, [loop.Body], false);
          return loop with { Condition = condition!, Body = bodies[0] };
        }
        case IrDoWhile loop: {
          var (condition, bodies) = this.Loop(loop.Condition, [loop.Body], true);
          return loop with { Condition = condition!, Body = bodies[0] };
        }
        case IrFor loop: {
          var (condition, bodies) = this.Loop(loop.Condition, [loop.Body, loop.Step], false);
          return loop with { Condition = condition!, Body = bodies[0], Step = bodies[1], PerIteration = [.. loop.PerIteration.Select(this.Renamed)] };
        }
        case IrForEachCollection or IrForEachSequence: {
          var source = this.Visit(IrTree.Expressions(statement)[0]).Expression;
          return IrTree.With(statement, [source], this.Loop(null, IrTree.Blocks(statement), false).Bodies);
        }
        case IrSwitch choice:
          return this.Switch(choice);
        case IrTry attempt:
          return this.Try(attempt);
        case IrBreak:
          this.Leave(false);
          return statement;
        case IrContinue:
          this.Leave(true);
          return statement;
        case IrReturn { Value: not null } given when calls is not null:
          return this.Return(given);
        case IrFieldStore store when calls?.IsFollowed(store.Field) == true:
          return this.Stored(store);
        default: {
          // A scope of a resource, whose block runs once, among them.
          var expressions = IrTree.Expressions(statement).Select(expression => this.Visit(expression).Expression).ToList();
          var blocks = IrTree.Blocks(statement).Select(this.Block).ToList();
          if (statement is IrStore store)
            this.Accessed(store.Index, store.Value);
          this.Returns |= statement is IrReturn && this._state is not null;
          if (statement is IrReturn or IrThrow or IrRethrow or IrYieldBreak)
            this._state = null;
          return IrTree.With(statement, expressions, blocks);
        }
      }
    }

    private IrLocal Renamed(IrLocal local) => retyped.TryGetValue(local, out var integer) ? integer.Integer : local;

    /// <summary>Takes a value for a variable, and gives the value to write.</summary>
    private IrExpr Assigned(IrLocal local, IrExpr expression) {
      var value = this.Visit(expression);
      this.Write(local, value.Range, this.Gain(local, expression));
      if (local.Type == IrType.F64)
        this.Read(expression, read => this._links.Add((local, read)));
      if (!retyped.TryGetValue(local, out var integer))
        return value.Expression;

      if (value.Whole is null)
        this.Forced.Add(local);
      return Stepped(integer.Integer, local, expression, value) ?? Whole(value, integer.Integer.Type);
    }

    /// <summary>
    /// The step of a counter in the counter's own type, <c>i = i - 1</c>, where a condition shows that the numbers fit a
    /// narrower one: a loop that ends with it is still one a target writes as <c>for</c>. <see langword="null"/> for any other value.
    /// </summary>
    private static IrBinary? Stepped(IrLocal integer, IrLocal local, IrExpr expression, Visited value)
      => expression is IrBinary { Left: IrLocalRef counter, Right: IrConst } && counter.Local == local && value.Whole is IrBinary { Right: var amount } step && step.Type != integer.Type
        ? new IrBinary(step.Op, new IrLocalRef(integer) { Origins = counter.Origins }, To(integer.Type, amount)) { Origins = expression.Origins }
        : null;

    /// <summary>Writes a variable.</summary>
    /// <param name="local">The variable.</param>
    /// <param name="range">Its values from here on; <see langword="null"/> where they may be anything.</param>
    /// <param name="gain">What the write adds to the value in front of it; <see langword="null"/> where it does something else.</param>
    private void Write(IrLocal local, Interval? range, Interval? gain = null) {
      if (this._state is null || uses.Placed.Contains(local))
        return;

      this.Gained(local, gain);
      this._state = range is { } known ? this._state.SetItem(local, known) : this._state.Remove(local);
      if (!this._searching)
        this.Written[local] = this.Written.TryGetValue(local, out var before) ? before is { } some && range is { } more ? some.With(more) : null : range;
    }

    /// <summary>The integer a value is: a double whose tree has no integer form is one all the same, or never computed.</summary>
    private static IrExpr Whole(Visited value, IrType type) => value.Whole is { } whole ? To(type, whole) : new IrConvert(type, value.Expression, IrConversion.Saturate);

    private IrIf If(IrIf choice) {
      var (condition, holds, fails) = this.Condition(choice.Condition);
      this._state = holds;
      var then = this.Block(choice.Then);
      var after = this._state;
      this._state = fails;
      var otherwise = choice.Else is null ? null : this.Block(choice.Else);
      this._state = Join(after, this._state);
      return choice with { Condition = condition.Expression, Then = then, Else = otherwise };
    }

    private IrSwitch Switch(IrSwitch choice) {
      var value = this.Visit(choice.Value).Expression;
      var entry = this._state;
      var frame = new Frame();
      this._frames.Add(frame);
      var after = choice.Sections.Any(section => section.IsDefault) ? null : entry;
      var sections = new List<IrSwitchSection>();
      foreach (var section in choice.Sections) {
        this._state = entry;
        sections.Add(section with { Body = this.Block(section.Body) });
        after = Join(after, this._state);
      }

      this._frames.RemoveAt(this._frames.Count - 1);
      this._state = Join(after, frame.Broken);
      return choice with { Value = value, Sections = sections };
    }

    /// <summary>An exception may come from anywhere: behind it nothing is known of the variables the statements in front of it write.</summary>
    private IrStmt Try(IrTry attempt) {
      var entry = this._state;
      var final = attempt.Finally;
      if (final is not null)
        this._frames.Add(new() { Finally = [.. uses.Written([final])] });

      var body = this.Block(attempt.Body);
      var after = this._state;
      var caught = this.Without(entry, uses.Written([attempt.Body]));
      var filters = new List<IrExpr>();
      foreach (var clause in attempt.Catches) {
        this._state = caught;
        if (clause.Filter is not null)
          filters.Add(this.Visit(clause.Filter).Expression);
      }

      var handlers = new List<IrBlock>();
      foreach (var clause in attempt.Catches) {
        this._state = caught;
        handlers.Add(this.Block(clause.Body));
        after = Join(after, this._state);
      }

      if (final is null) {
        this._state = after;
        return IrTree.With(attempt, filters, [body, .. handlers]);
      }

      this._frames.RemoveAt(this._frames.Count - 1);
      this._state = this.Without(entry, uses.Written([attempt.Body, .. attempt.Catches.Select(clause => clause.Body)]));
      var last = this.Block(final);
      this._state = this._state is null ? null : this.Without(after, uses.Written([final]));
      return IrTree.With(attempt, filters, [body, .. handlers, last]);
    }

    /// <summary>Takes the state to the loop or switch a <c>break</c> or <c>continue</c> leaves, past every <c>finally</c> on the way.</summary>
    private void Leave(bool continues) {
      for (var index = this._frames.Count - 1; ; --index) {
        var frame = this._frames[index];
        if (frame.Finally is { } written)
          this._state = this.Without(this._state, written);
        if (frame.Finally is not null || (continues && !frame.IsLoop))
          continue;

        if (continues)
          frame.Continued = Join(frame.Continued, this._state);
        else
          frame.Broken = Join(frame.Broken, this._state);
        this._state = null;
        return;
      }
    }

    // The loops.

    /// <summary>A loop: its condition, if it has one, and its blocks, the step last.</summary>
    private (IrExpr? Condition, List<IrBlock> Bodies) Loop(IrExpr? condition, IReadOnlyList<IrBlock> blocks, bool runsFirst) {
      var gains = this.GainsOf(blocks);
      this._loops.Add(gains);
      Func<ImmutableDictionary<IrLocal, Interval>, ImmutableDictionary<IrLocal, Interval>>? tested = null;
      if (this._state is { } entry) {
        var searching = this._searching;
        this._searching = true;
        (this._state, var passed) = this.Head(entry, () => this.Pass(condition, blocks, runsFirst));
        this._searching = searching;
        if (passed is not null)
          tested = state => this.Bounded(state, entry, passed, state);
      }

      var (rebuilt, bodies, after) = this.Pass(condition, blocks, runsFirst, tested);
      this._loops.RemoveAt(this._loops.Count - 1);
      this._state = after?.RemoveRange(gains.Values);
      return (rebuilt, bodies);
    }

    /// <summary>What holds whenever a pass begins, and at the end of one that another follows; <see langword="null"/> where none does, or that is not known.</summary>
    private (ImmutableDictionary<IrLocal, Interval> Head, ImmutableDictionary<IrLocal, Interval>? Passed) Head(ImmutableDictionary<IrLocal, Interval> entry, Func<object> pass) {
      ImmutableDictionary<IrLocal, Interval>? passed = null;
      ImmutableDictionary<IrLocal, Interval> Next(ImmutableDictionary<IrLocal, Interval> head) {
        this._state = head;
        pass();
        passed = this._state;
        return passed is null ? entry : this.Bounded(Join(entry, passed)!, entry, passed, passed);
      }

      var head = entry;
      while (true) {
        if (this._visits > Budget)
          return (_nothing, null);

        var next = Next(head);
        if (IsIn(next, head))
          break;
        head = _nothing.SetItems(head.Where(pair => next.ContainsKey(pair.Key)).Select(pair => KeyValuePair.Create(pair.Key, pair.Value.Widened(next[pair.Key]))));
      }

      // Narrower, if that holds of a further pass as well.
      var narrower = Next(head);
      var wide = passed;
      return IsIn(Next(narrower), narrower) ? (narrower, passed) : (head, wide);
    }

    /// <summary>One pass from the state at the head: it leaves the state at its end, and gives the one behind the loop.</summary>
    /// <param name="condition">The condition, if the loop has one.</param>
    /// <param name="blocks">The blocks, the step last.</param>
    /// <param name="runsFirst">Whether the condition is tested behind them.</param>
    /// <param name="tested">What more is known behind a test in front of them that held.</param>
    private (IrExpr? Condition, List<IrBlock> Bodies, ImmutableDictionary<IrLocal, Interval>? After) Pass(IrExpr? condition, IReadOnlyList<IrBlock> blocks, bool runsFirst, Func<ImmutableDictionary<IrLocal, Interval>, ImmutableDictionary<IrLocal, Interval>>? tested = null) {
      this._state = this._state?.SetItems(this._loops[^1].Values.Select(gained => KeyValuePair.Create(gained, new Interval(0, 0))));
      var frame = new Frame { IsLoop = true };
      this._frames.Add(frame);
      IrExpr? rebuilt = null;
      var after = this._state;
      void Test() {
        if (condition is null)
          return;
        var (value, holds, fails) = this.Condition(condition);
        (rebuilt, this._state, after) = (value.Expression, holds, fails);
      }

      if (!runsFirst)
        Test();
      if (!runsFirst && tested is not null && this._state is { } begun)
        this._state = tested(begun);
      var bodies = new List<IrBlock> { this.Block(blocks[0]) };
      this._state = Join(this._state, frame.Continued);
      if (runsFirst)
        Test();
      bodies.AddRange(blocks.Skip(1).Select(this.Block));
      this._frames.RemoveAt(this._frames.Count - 1);
      if (condition is null)
        after = Join(after, this._state);
      return (rebuilt, bodies, Join(after, frame.Broken));
    }

    // The conditions.

    /// <summary>Visits a truth value: the states in which it holds and in which it does not, <see langword="null"/> where it never does.</summary>
    private (Visited Value, ImmutableDictionary<IrLocal, Interval>? Holds, ImmutableDictionary<IrLocal, Interval>? Fails) Condition(IrExpr expression) {
      switch (expression) {
        case IrConst constant:
          return (new(expression, null), constant.Value != 0 ? this._state : null, constant.Value != 0 ? null : this._state);
        case IrUnary { Op: IrUnaryOp.LogicalNot } negation: {
          var (value, holds, fails) = this.Condition(negation.Operand);
          return (value with { Expression = negation with { Operand = value.Expression } }, fails, holds);
        }
        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } both:
          return this.Both(both, both.Op == IrBinaryOp.LogicalAnd);
        case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison: {
          var (left, right) = (this.Visit(comparison.Left), this.Visit(comparison.Right));
          this.Link(comparison);
          var value = new Visited(Compared(comparison, left, right), null, null, left.Counts || right.Counts);
          // A whole number is itself: the test of an index for being one.
          if (value is { Counts: true, Expression: IrBinary { Op: IrBinaryOp.Equal } same } && same.Left == same.Right && IsPure(same.Left))
            return (value, this._state, null);

          return left.Range is { } low && right.Range is { } high && !Writes(comparison)
            ? (value, this.Bounded(comparison.Op, comparison, low, high), this.Bounded(Opposite(comparison.Op), comparison, low, high))
            : (value, this._state, this._state);
        }
        default: {
          var value = this.Visit(expression);
          return (value, this._state, this._state);
        }
      }
    }

    /// <summary>Two conditions, the second one visited where the first one leaves the result open; one the intervals decide is left out.</summary>
    private (Visited Value, ImmutableDictionary<IrLocal, Interval>? Holds, ImmutableDictionary<IrLocal, Interval>? Fails) Both(IrBinary both, bool and) {
      var reached = this._state is not null;
      var (left, holds, fails) = this.Condition(both.Left);
      // For "and" the second one runs where the first one holds, for "or" where it does not.
      var (open, closed) = and ? (holds, fails) : (fails, holds);
      this._state = open;
      var (right, rightHolds, rightFails) = this.Condition(both.Right);
      var (goes, ends) = and ? (rightHolds, rightFails) : (rightFails, rightHolds);
      var value = new Visited(both with { Left = left.Expression, Right = right.Expression }, null, null, left.Counts || right.Counts);
      if (reached && closed is null && left.Counts && IsPure(left.Expression))
        value = right with { Counts = true };
      else if (open is not null && ends is null && right.Counts && IsPure(right.Expression))
        value = left with { Counts = true };
      closed = Join(closed, ends);
      return and ? (value, goes, closed) : (value, closed, goes);
    }

    private static IrBinaryOp Opposite(IrBinaryOp op) => op switch {
      IrBinaryOp.Equal => IrBinaryOp.NotEqual,
      IrBinaryOp.NotEqual => IrBinaryOp.Equal,
      IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
      IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
      IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
      _ => IrBinaryOp.Less
    };

    /// <summary>The same comparison with its sides exchanged.</summary>
    private static IrBinaryOp Mirrored(IrBinaryOp op) => op switch {
      IrBinaryOp.Less => IrBinaryOp.Greater,
      IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
      IrBinaryOp.Greater => IrBinaryOp.Less,
      IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
      _ => op
    };

    /// <summary>The state with what a comparison that holds says of the variables on its sides.</summary>
    private ImmutableDictionary<IrLocal, Interval>? Bounded(IrBinaryOp op, IrBinary comparison, Interval left, Interval right)
      => this.Narrowed(this.Narrowed(this._state, comparison.Left, left, right.Bound(op, left)), comparison.Right, right, left.Bound(Mirrored(op), right));

    /// <summary>The state in which an expression, whose values are known, has one of some values only.</summary>
    private ImmutableDictionary<IrLocal, Interval>? Narrowed(ImmutableDictionary<IrLocal, Interval>? state, IrExpr expression, Interval range, Interval values) {
      if (state is null || range.And(values) is not { } left)
        return null;
      if (left == range)
        return state;

      switch (expression) {
        case IrLocalRef { Local: var local }:
          return uses.Placed.Contains(local) ? state : state.SetItem(local, left);
        case IrConvert { Operand: var operand } convert when this.Values(operand) is { } converted: {
          // The conversion of a value the type holds is that value; one beyond an end saturates to that end alone,
          // and one that wraps to a type of the same width is the same number where both types hold it.
          var isKept = convert.Type.IsInteger
            ? converted.IsIn(convert.Type) || convert.Contract == IrConversion.Trap || (operand.Type.IsInteger && operand.Type.Bits == convert.Type.Bits && left.IsIn(operand.Type))
            : converted.IsExact;
          return isKept ? this.Narrowed(state, operand, converted, left)
            : convert.Contract == IrConversion.Saturate ? this.Narrowed(state, operand, converted, Unsaturated(left, Interval.Of(convert.Type)))
            : state;
        }
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum when this.Values(sum.Left) is { } a && this.Values(sum.Right) is { } b
          && (sum.Op == IrBinaryOp.Add ? a + b : a - b) is var exact && (sum.Type.IsInteger ? exact.IsIn(sum.Type) : exact.IsExact):
          return sum.Op == IrBinaryOp.Add
            ? this.Narrowed(this.Narrowed(state, sum.Left, a, left - b), sum.Right, b, left - a)
            : this.Narrowed(this.Narrowed(state, sum.Left, a, left + b), sum.Right, b, a - left);
        default:
          return state;
      }
    }

    /// <summary>
    /// The state behind an access to an element: it traps for an index outside the array or list, so the index was inside
    /// (#3907). Nothing evaluated behind the index may write a variable the index reads.
    /// </summary>
    private void Accessed(IrExpr index, params IEnumerable<IrExpr> behind) {
      if (!behind.Any(Writes))
        this.Passed(index, Interval.Index);
    }

    /// <summary>The state behind an expression that traps, or whose user does, for every value but some.</summary>
    private void Passed(IrExpr expression, Interval values) {
      // An index made of accesses would ask for theirs again at each level.
      if (this._state is null || this._asks || Writes(expression))
        return;

      this._asks = true;
      if (this.Values(expression) is { } range)
        this._state = this.Narrowed(this._state, expression, range, values);
      this._asks = false;
    }

    /// <summary>The values that saturate to some of a type.</summary>
    private static Interval Unsaturated(Interval values, Interval type) => new(values.Low > type.Low ? values.Low : Interval.All.Low, values.High < type.High ? values.High : Interval.All.High);

    /// <summary>
    /// The values of an operand without an effect, as the walk finds them here. Of one with a condition inside only the
    /// type is asked: each condition would visit its operands again, and those inside them again.
    /// </summary>
    private Interval? Values(IrExpr expression) => (IrTree.Nodes(expression).Any(node => node.Type == IrType.Bool) ? Opaque(expression) : this.Visit(expression)).Range;

    // The expressions.

    private static bool IsPure(IrExpr expression) => expression switch {
      IrConst or IrLocalRef => true,
      IrConvert { Contract: not IrConversion.Trap } or IrConditional or IrUnary { Op: not IrUnaryOp.NegateChecked }
        or IrBinary { Op: not (IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked or IrBinaryOp.Divide or IrBinaryOp.Remainder) }
        or IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max } => IrTree.Operands(expression).All(IsPure),
      _ => false
    };

    private static bool Writes(IrExpr expression) => IrTree.Nodes(expression).Any(node => node is IrStep or IrBlockValue or IrBind);

    /// <summary>The variables whose integers the integer of a tree is computed from.</summary>
    private void Read(IrExpr expression, Action<IrLocal> found) {
      if (this._searching)
        return;

      switch (expression) {
        case IrLocalRef { Type.Kind: IrTypeKind.F64 } reference:
          found(reference.Local);
          break;
        case IrCall { Type.Kind: IrTypeKind.F64 } call when calls?.IsOwn(call.Function) == true:
          found(Calls.Result(call.Function));
          break;
        case IrStep { Type.Kind: IrTypeKind.F64, Target: IrLocalRef stepped }:
          found(stepped.Local);
          break;
        case IrBind { Type.Kind: IrTypeKind.F64 } bind:
          found(bind.Local);
          break;
        case IrUnary { Type.Kind: IrTypeKind.F64 } or IrBinary { Type.Kind: IrTypeKind.F64 } or IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Type.Kind: IrTypeKind.F64 }:
          foreach (var operand in IrTree.Operands(expression))
            this.Read(operand, found);
          break;
        case IrConditional { Type.Kind: IrTypeKind.F64 } choice:
          this.Read(choice.WhenTrue, found);
          this.Read(choice.WhenFalse, found);
          break;
      }
    }

    private void Link(IrBinary comparison) {
      this.Read(comparison.Left, left => this._compared.Add(left));
      this.Read(comparison.Right, right => this._compared.Add(right));
      this.Read(comparison.Left, left => this.Read(comparison.Right, right => {
        this._links.Add((left, right));
        this._links.Add((right, left));
      }));
    }

    /// <summary>
    /// An integer expression as one of <c>i32</c> or <c>i64</c>, whose value the type holds, or that never runs: a
    /// constant the function never gets to may be any.
    /// </summary>
    private static IrExpr To(IrType type, IrExpr whole) => whole switch {
      _ when whole.Type == type => whole,
      IrConst constant when new Interval(constant.Value, constant.Value).IsIn(type) => constant with { Type = type },
      // A long read as the int its value is, and made a long again.
      IrConvert { Type: var narrow, Operand: IrLocalRef { Local.Type: var wide } variable } when narrow == IrType.I32 && wide == IrType.I64 && type == wide => variable,
      _ => new IrConvert(type, whole)
    };

    private static IrExpr Compared(IrBinary comparison, Visited left, Visited right) {
      if (!(left.Counts || right.Counts) || left.Whole is not { } a || right.Whole is not { } b)
        return comparison with { Left = left.Expression, Right = right.Expression };

      var type = left.Range!.Value.With(right.Range!.Value).Storage;
      return comparison with { Left = To(type, a), Right = To(type, b) };
    }

    private Visited Visit(IrExpr expression) {
      ++this._visits;
      switch (expression) {
        case IrConst constant:
          return Constant(constant);
        case IrLocalRef reference:
          return this.Local(reference, reference.Local);
        case IrStep { Target: IrLocalRef target } step:
          return this.Step(step, target);
        case IrBind bind:
          return this.Bind(bind);
        case IrConvert convert:
          return this.Convert(convert);
        case IrUnary { Op: IrUnaryOp.LogicalNot } or IrBinary { Op: >= IrBinaryOp.Equal }: {
          var (value, holds, fails) = this.Condition(expression);
          this._state = Join(holds, fails);
          return value;
        }
        case IrUnary unary:
          return this.Unary(unary);
        case IrBinary binary:
          return this.Binary(binary);
        case IrConditional choice:
          return this.Conditional(choice);
        case IrCoalesce coalesce: {
          var value = this.Visit(coalesce.Value).Expression;
          var known = this._state;
          var fallback = this.Visit(coalesce.Fallback).Expression;
          this._state = Join(known, this._state);
          return Opaque(coalesce with { Value = value, Fallback = fallback });
        }
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [var argument] }: {
          var value = this.Visit(argument);
          this.Conversion(expression);
          return value is { Counts: true, Whole: { } whole, Range: { } range }
            ? new(whole.Type == expression.Type ? whole : new IrConvert(expression.Type, whole) { Origins = expression.Origins }, range.Wrapped(expression.Type), null, true)
            : Opaque(IrTree.With(expression, [value.Expression]));
        }
        case IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var second] } nearer:
          return this.Nearer(nearer, first, second);
        case IrCall call when calls?.IsOwn(call.Function) == true:
          return this.Call(call);
        case IrNew made when calls?.Objects.Constructors.ContainsKey(made.Constructor.Function) == true:
          return this.Made(made);
        case IrFieldLoad load when calls?.IsFollowed(load.Field) == true:
          return this.Loaded(load);
        case IrBlockValue value: {
          var body = this.Block(value.Body);
          return Opaque(value with { Body = body, Value = this.Visit(value.Value).Expression });
        }
        default: {
          var operands = IrTree.Operands(expression).Select(operand => this.Visit(operand).Expression).ToList();
          if (expression is IrThrowExpression)
            this._state = null;
          if (expression is IrArrayLoad load)
            this.Accessed(load.Index);
          else if (expression is IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListSet, Arguments: [_, var index, ..] } access)
            this.Accessed(index, access.Arguments.Skip(2));
          return Opaque(IrTree.With(expression, operands));
        }
      }
    }

    /// <summary>An expression of which its type says all there is to know, but for a length.</summary>
    private static Visited Opaque(IrExpr expression) => new(expression, expression switch {
      IrArrayLength
        or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength }
        or IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.MapCount or IrCollectionOp.SetCount } => Interval.Length,
      { Type: { IsInteger: true, Bits: <= 64 } type } => Interval.Of(type),
      _ => null
    });

    private static Visited Constant(IrConst constant) {
      if (constant.Type is { IsInteger: true, Bits: <= 64 }) {
        Int128 number = constant.Type == IrType.U64 ? (ulong)constant.Value : constant.Value;
        return new(constant, new(number, number));
      }

      if (constant.Type != IrType.F64 || BitConverter.Int64BitsToDouble(constant.Value) is var value && (Math.Truncate(value) != value || Math.Abs(value) >= 1L << 53 || (value == 0 && double.IsNegative(value))))
        return new(constant, null);

      var range = new Interval((long)value, (long)value);
      return new(constant, range, new IrConst(range.Storage, (long)value));
    }

    private Visited Local(IrExpr expression, IrLocal local) {
      var known = this._state?.TryGetValue(local, out var found) == true ? found : (Interval?)null;
      if (!retyped.TryGetValue(local, out var integer))
        return known is { } range ? new(expression, range) : Opaque(expression);

      // Behind a test the value may be an int though the variable is a long; behind a handler it is still one of those written.
      var here = known ?? integer.Range;
      IrExpr whole = new IrLocalRef(integer.Integer) { Origins = expression.Origins };
      if (here.Storage == IrType.I32)
        whole = To(IrType.I32, whole);
      return new(new IrConvert(IrType.F64, whole), here, whole, true);
    }

    private Visited Step(IrStep step, IrLocalRef target) {
      var before = this.Local(target, target.Local);
      var one = new Interval(1, 1);
      Interval? after = before.Range is not { } range ? null : step.Increment ? range + one : range - one;
      if (step.Type is { IsInteger: true, Bits: <= 64 })
        after = Fitted(after ?? Interval.Of(step.Type), step.Type, step.Trap);
      else
        after = after?.Rounded();
      // One that wraps, or that a double rounds, has added something else.
      var gain = before.Range is { } values && (step.Trap || Holds(step.Type, step.Increment ? values + one : values - one)) ? step.Increment ? one : -one : (Interval?)null;
      this.Write(target.Local, after, gain);
      var value = step.Postfix ? before.Range : after;
      if (!retyped.TryGetValue(target.Local, out var integer))
        return new(step, value);

      var whole = new IrStep(new IrLocalRef(integer.Integer) { Origins = target.Origins }, step.Increment, step.Postfix, false) { Origins = step.Origins };
      return new(new IrConvert(IrType.F64, whole), value ?? integer.Range, whole, true);
    }

    private Visited Bind(IrBind bind) {
      var value = this.Assigned(bind.Local, bind.Value);
      var known = this._state?.TryGetValue(bind.Local, out var found) == true ? found : (Interval?)null;
      if (!retyped.TryGetValue(bind.Local, out var integer))
        return known is { } range ? new(bind with { Value = value }, range) : Opaque(bind with { Value = value });

      var whole = new IrBind(integer.Integer, value) { Origins = bind.Origins };
      return new(new IrConvert(IrType.F64, whole), known ?? integer.Range, whole, true);
    }

    /// <summary>The values an integer operation leaves in a type: one that traps has no other, one that wraps may have any.</summary>
    private static Interval Fitted(Interval range, IrType type, bool traps) => traps ? range.And(Interval.Of(type)) ?? Interval.Of(type) : range.Wrapped(type);

    /// <summary>Notes the variables a conversion to an integer reads.</summary>
    private void Conversion(IrExpr expression) {
      if (expression is IrConvert { Type.IsInteger: true, Operand: var operand })
        this.Read(operand, local => this._converted.Add(local));
      else if (expression is IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [var argument] })
        this.Read(argument, local => this._converted.Add(local));
    }

    private Visited Convert(IrConvert convert) {
      var value = this.Visit(convert.Operand);
      this.Conversion(convert);
      var type = convert.Type;
      var rebuilt = convert with { Operand = value.Expression };
      if (type == IrType.F64) {
        if (!convert.Operand.Type.IsInteger || value.Range is not { } numbers)
          return new(rebuilt, null);
        numbers = numbers.Rounded();
        return new(rebuilt, numbers, numbers.IsExact ? To(numbers.Storage, value.Expression) : null, value.Counts);
      }

      if (type is not { IsInteger: true, Bits: <= 64 })
        return new(rebuilt, null);

      var every = Interval.Of(type);
      if (value.Range is not { } range)
        return new(rebuilt, every);

      if (convert.Contract == IrConversion.Trap)
        this.Passed(convert.Operand, every);
      var result = range.IsIn(every) || convert.Contract == IrConversion.Wrap ? range.Wrapped(type)
        : convert.Contract == IrConversion.Trap ? Fitted(range, type, true)
        : new(Int128.Clamp(range.Low, every.Low, every.High), Int128.Clamp(range.High, every.Low, every.High));
      if (convert.Operand.Type != IrType.F64 || !value.Counts || value.Whole is not { } whole)
        return new(rebuilt, result, null, value.Counts);

      if (range.IsIn(every))
        return new(whole.Type == type ? whole : new IrConvert(type, whole) { Origins = convert.Origins }, result, null, true);
      if (convert.Contract == IrConversion.Trap)
        return new(convert with { Operand = whole }, result, null, true);

      // Integers have no conversion that saturates: the nearer end first.
      var ended = To(IrType.I64, whole);
      if (range.High > every.High)
        ended = new IrIntrinsic(IrIntrinsicOp.Min, IrType.I64, [ended, new IrConst(IrType.I64, (long)every.High)]);
      if (range.Low < every.Low)
        ended = new IrIntrinsic(IrIntrinsicOp.Max, IrType.I64, [ended, new IrConst(IrType.I64, (long)every.Low)]);
      return new(new IrConvert(type, ended) { Origins = convert.Origins }, result, null, true);
    }

    private Visited Unary(IrUnary unary) {
      var value = this.Visit(unary.Operand);
      var rebuilt = unary with { Operand = value.Expression };
      if (unary.Type != IrType.F64)
        return Opaque(rebuilt);

      // The negation of a zero is a negative one.
      if (value.Range is not { } range || range.And(new(0, 0)) is not null)
        return new(rebuilt, null);
      return new(rebuilt, -range, value.Whole is { } whole ? new IrUnary(IrUnaryOp.Negate, To((-range).With(range).Storage, whole)) : null, value.Counts);
    }

    private Visited Binary(IrBinary binary) {
      var (left, right) = (this.Visit(binary.Left), this.Visit(binary.Right));
      var rebuilt = binary with { Left = left.Expression, Right = right.Expression };
      if (left.Range is not { } a || right.Range is not { } b)
        return Opaque(rebuilt);

      if (binary.Type != IrType.F64)
        return binary.Type is { IsInteger: true, Bits: <= 64 } type ? new(rebuilt, Integers(binary.Op, type, a, b), null, left.Counts || right.Counts) : new(rebuilt, null);

      var zero = new Interval(0, 0);
      Interval? result = binary.Op switch {
        IrBinaryOp.Add when IsBounded(a.Low, b.High) && IsBounded(b.Low, a.High) => a + b,
        IrBinaryOp.Subtract when IsBounded(a.Low, -b.Low) && IsBounded(-b.High, a.High) => a - b,
        // A zero times a negative number is a negative zero, and so is the remainder of a negative multiple.
        IrBinaryOp.Multiply when a.IsExact && b.IsExact && !(a.And(zero) is not null && b.Low < 0) && !(b.And(zero) is not null && a.Low < 0) => a * b,
        IrBinaryOp.Remainder when a.Low >= 0 && a.IsExact && b.IsExact && b.And(zero) is null => a % b,
        IrBinaryOp.Divide => a / b,
        _ => null
      };
      if (result?.Rounded() is not { } range)
        return new(rebuilt, null);
      if (!range.IsExact || left.Whole is not { } x || right.Whole is not { } y)
        return new(rebuilt, range);

      var storage = range.With(a).With(b).Storage;
      return new(rebuilt, range, new IrBinary(binary.Op, To(storage, x), To(storage, y)) { Origins = binary.Origins }, left.Counts || right.Counts);
    }

    /// <summary>
    /// The smaller or the larger of two numbers (#3701): of two whole numbers it is one of them. Neither is a negative zero
    /// or no number, for which a double has rules of its own.
    /// </summary>
    private Visited Nearer(IrIntrinsic nearer, IrExpr first, IrExpr second) {
      var (left, right) = (this.Visit(first), this.Visit(second));
      var rebuilt = IrTree.With(nearer, [left.Expression, right.Expression]);
      if (left.Range is not { } a || right.Range is not { } b)
        return Opaque(rebuilt);

      var range = nearer.Op == IrIntrinsicOp.Min ? a.Least(b) : a.Most(b);
      if (nearer.Type != IrType.F64 || left.Whole is not { } x || right.Whole is not { } y)
        return new(rebuilt, range, null, left.Counts || right.Counts);

      var storage = a.With(b).Storage;
      return new(rebuilt, range, new IrIntrinsic(nearer.Op, storage, [To(storage, x), To(storage, y)]) { Origins = nearer.Origins }, left.Counts || right.Counts);
    }

    /// <summary>Whether two ends are not both open to opposite sides, where two infinities would give no number.</summary>
    private static bool IsBounded(Int128 low, Int128 high) => low > Interval.All.Low || high < Interval.All.High;

    private static Interval Integers(IrBinaryOp op, IrType type, Interval a, Interval b) => op switch {
      IrBinaryOp.Add => (a + b).Wrapped(type),
      IrBinaryOp.Subtract => (a - b).Wrapped(type),
      IrBinaryOp.Multiply => (a * b).Wrapped(type),
      IrBinaryOp.AddChecked => Fitted(a + b, type, true),
      IrBinaryOp.SubtractChecked => Fitted(a - b, type, true),
      IrBinaryOp.And when a.Low >= 0 || b.Low >= 0 => new(0, a.Low < 0 ? b.High : b.Low < 0 ? a.High : Int128.Min(a.High, b.High)),
      IrBinaryOp.Remainder when b.And(new(0, 0)) is null => a % b,
      _ => Interval.Of(type)
    };

    private Visited Conditional(IrConditional choice) {
      var reached = this._state is not null;
      var (condition, holds, fails) = this.Condition(choice.Condition);
      this._state = holds;
      var whenTrue = this.Visit(choice.WhenTrue);
      var after = this._state;
      this._state = fails;
      var whenFalse = this.Visit(choice.WhenFalse);
      this._state = Join(after, this._state);
      if (reached && condition.Counts && IsPure(condition.Expression) && (holds is null || fails is null))
        return fails is null ? whenTrue : whenFalse;

      var rebuilt = choice with { Condition = condition.Expression, WhenTrue = whenTrue.Expression, WhenFalse = whenFalse.Expression };
      if (whenTrue.Range is not { } a || whenFalse.Range is not { } b)
        return Opaque(rebuilt);

      var range = a.With(b);
      return new(rebuilt, range, choice.Type == IrType.F64 && whenTrue.Whole is { } x && whenFalse.Whole is { } y
        ? new IrConditional(condition.Expression, To(range.Storage, x), To(range.Storage, y)) { Origins = choice.Origins }
        : null, whenTrue.Counts || whenFalse.Counts);
    }

  }

}
