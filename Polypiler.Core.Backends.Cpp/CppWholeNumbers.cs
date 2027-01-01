using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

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
internal static partial class CppWholeNumbers {

  /// <summary>The bound no value of an interval reaches: from here on a double skips integers.</summary>
  private const double Limit = 9007199254740992.0;

  /// <summary>The most rounds the intervals take to settle before the variables still growing are given up.</summary>
  private const int Rounds = 16;

  /// <summary>
  /// The most times one call is taken to run a statement where nothing says how often (#3919): at one a nanosecond that is
  /// three days. A step of 16, the block of most ciphers, stays below 2^53 until then.
  /// </summary>
  private const long MostPasses = 1L << 48;

  /// <summary>The module with the counters of its loops made integers.</summary>
  /// <param name="module">The module.</param>
  /// <param name="counts">The fields that count what a block holds; <see langword="null"/> for none.</param>
  /// <param name="byTime">Whether a loop nothing bounds ends as well: after <see cref="MostPasses"/>. What a bound gives is narrower, so that is for what is left.</param>
  /// <param name="ranges">What the integers floats are made of can be where they stand; <see langword="null"/> where their types say it.</param>
  /// <param name="exact">The <c>i64</c> variables that are whole numbers a double holds; <see langword="null"/> for none.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module, CppFillCounts? counts = null, bool byTime = false, CppWholeTrees? ranges = null, CppExactLocals? exact = null) {
    ArgumentNullException.ThrowIfNull(module);
    return new Calls(module, counts ?? CppFillCounts.None, byTime ? MostPasses : null, ranges, exact ?? CppExactLocals.None).Lowered();
  }

  /// <summary>Whether an expression makes an integer of any size of a float, <c>BigInt(i * 8)</c>.</summary>
  /// <param name="expression">The expression.</param>
  public static bool IsOfAnySize(IrExpr expression) => expression is IrConvert { Type.IsBigInt: true, Operand.Type.Kind: IrTypeKind.F64 };

  /// <summary>The whole numbers from one to another; none where the lowest is above the highest.</summary>
  private readonly record struct Interval(Int128 Low, Int128 High) {

    public static readonly Interval None = new(1, 0);

    public bool IsNone => this.Low > this.High;

    public bool Fits => this.IsNone || (this.Low >= int.MinValue && this.High <= int.MaxValue);

    public Interval With(Interval other) => this.IsNone ? other : other.IsNone ? this : new(Int128.Min(this.Low, other.Low), Int128.Max(this.High, other.High));

    /// <summary>The smaller or the larger of the numbers of two intervals.</summary>
    public static Interval Nearer(IrIntrinsicOp op, Interval left, Interval right) => left.IsNone || right.IsNone ? None
      : op == IrIntrinsicOp.Min ? new(Int128.Min(left.Low, right.Low), Int128.Min(left.High, right.High))
      : new(Int128.Max(left.Low, right.Low), Int128.Max(left.High, right.High));

    /// <summary>What a product or a remainder makes of two intervals; <see langword="null"/> where a double may round.</summary>
    public static Interval? Of(IrBinaryOp op, Interval left, Interval right) {
      if (left.IsNone || right.IsNone)
        return None;

      if (op == IrBinaryOp.Remainder)
        // The sign is the dividend's; no divisor is zero.
        return right.Low > 0 ? new(left.Low >= 0 ? 0 : Int128.Max(left.Low, 1 - right.High), left.High <= 0 ? 0 : Int128.Min(left.High, right.High - 1)) : null;

      Int128[] products = [left.Low * right.Low, left.Low * right.High, left.High * right.Low, left.High * right.High];
      return Exact(products.Min(), products.Max());
    }

    public static Interval? Exact(Int128 low, Int128 high) => low > -(Int128)Limit && high < (Int128)Limit ? new(low, high) : null;

  }

  /// <summary>A comparison of a variable with a bound, known to hold.</summary>
  /// <param name="Local">The variable.</param>
  /// <param name="Op">The comparison.</param>
  /// <param name="Bound">What it is compared with.</param>
  /// <param name="IsNow">Whether the bound still is what it was where it was compared; otherwise it is any value it ever has (#4468).</param>
  private sealed record Guard(IrLocal Local, IrBinaryOp Op, IrExpr Bound, bool IsNow = false);

  /// <summary>A value written to a variable, and what holds where it is.</summary>
  private sealed record Write(IrExpr Value, IReadOnlyList<Guard> Guards);

  /// <summary>A comparison that ends a loop: its variable, which nothing but one statement of every pass writes, by a step towards the bound.</summary>
  private sealed record Course(Guard Guard, IrExpr Start, Int128 By);

  /// <summary>A loop, by the comparisons that end it; none where nothing says how often it runs.</summary>
  private sealed record Loop(IReadOnlyList<Course> Courses);

  /// <summary>The number a tree of numbers, constants and globals nothing writes is, as the module computes it; <see langword="null"/> for any other expression.</summary>
  public static double? Number(IrExpr expression, IReadOnlyDictionary<string, double> constants) => expression switch {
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

  /// <summary>No globals.</summary>
  public static readonly IReadOnlyDictionary<string, double> NoConstants = new Dictionary<string, double>();

  private static readonly IrConst _one = new(IrType.F64, BitConverter.DoubleToInt64Bits(1));

  /// <summary>What a step of a variable of a type adds or takes away.</summary>
  private static IrConst One(IrType type) => type.Kind == IrTypeKind.F64 ? _one : new(type, 1);

  /// <summary>Every whole number below the bound.</summary>
  private static readonly Interval _exact = new(1 - (Int128)Limit, (Int128)Limit - 1);

  /// <summary>A loop nothing is known of.</summary>
  private static readonly Loop _unknown = new([]);

  /// <summary>The variables some statements write, those of the steps and the block values in them included.</summary>
  public static IEnumerable<IrLocal> Written(IEnumerable<IrStmt> statements) => statements.SelectMany(statement => statement switch {
    IrDeclare declaration => [declaration.Local],
    IrAssign assignment => [assignment.Local],
    _ => Enumerable.Empty<IrLocal>()
  }).Concat(statements.SelectMany(IrTree.Expressions).SelectMany(Written));

  /// <summary>The same with the elements of loops and what a catch or a scope holds, each of which may have the name of a variable outside.</summary>
  public static IEnumerable<IrLocal> WrittenOrDeclared(IReadOnlyList<IrStmt> statements) {
    var all = IrBodies.Statements(new IrBlock(statements)).ToList();
    return Written(all).Concat(all.SelectMany(CppDecidedConditions.Declared));
  }

  private static IEnumerable<IrLocal> Written(IrExpr expression) => IrTree.Nodes(expression).SelectMany(node => node switch {
    IrBlockValue value => Written(IrBodies.Statements(value.Body)),
    IrStep { Target: IrLocalRef stepped } => [stepped.Local],
    IrBind bind => [bind.Local],
    _ => []
  });

  /// <summary>The variables of a body a closure captures or a reference is made of, which something else than its statements may write.</summary>
  public static HashSet<IrLocal> Shared(IrBlock body) => [.. IrTree.Nodes(body).SelectMany(node => node switch {
    IrLambda lambda => lambda.Captures,
    IrRef or IrIntrinsic { Op: >= IrIntrinsicOp.Pin and <= IrIntrinsicOp.PointerCast } => IrTree.Operands(node).OfType<IrLocalRef>().Select(reference => reference.Local),
    _ => []
  })];

  /// <summary>A step of a variable, the loops that repeat it since the variable was declared, and how far it goes.</summary>
  private sealed record Stride(IrExpr By, bool Down, IReadOnlyList<Guard> Guards, IReadOnlyList<Loop> Loops);

  /// <summary>One function. Its body is walked once to find what is written where, and once more to retype it.</summary>
  /// <param name="function">The function.</param>
  /// <param name="parameters">Its <c>f64</c> parameters the calls of the module are followed for.</param>
  /// <param name="receiver">The object of a method; <see langword="null"/> in any other function.</param>
  /// <param name="constants">The numbers of the globals nothing writes, by name.</param>
  /// <param name="results">What a call in the function gives; <see langword="null"/> where it need not be a whole number.</param>
  /// <param name="counts">The fields that count what a block holds.</param>
  /// <param name="tests">The functions that give a number back and throw where it has a fraction, as <c>BigInt</c> of a number asks for.</param>
  /// <param name="ranges">What the integers floats are made of can be; <see langword="null"/> where their types say it.</param>
  /// <param name="exact">Its <c>i64</c> variables that are whole numbers a double holds.</param>
  /// <param name="most">The most times a statement runs where nothing says how often; <see langword="null"/> where that leaves its variables floats.</param>
  private sealed class Counters(IrFunction function, IReadOnlyList<IrLocal> parameters, IrLocal? receiver, IReadOnlyDictionary<string, double> constants, Func<Counters, Site, Interval?> results, CppFillCounts counts, long? most, IReadOnlySet<string> tests, CppWholeTrees? ranges, IReadOnlySet<IrLocal> exact) {

    /// <summary>The values written to each <c>f64</c> variable of the function; where the time bounds them, to each <c>i64</c> as well, which a pass in front may have made of one.</summary>
    private readonly Dictionary<IrLocal, List<Write>> _writes = function.Locals.Where(local => local is { Type.Kind: IrTypeKind.F64, IsReference: false } || (most is not null && local is { Type.Kind: IrTypeKind.I64, IsReference: false } && !function.Parameters.Contains(local))).Concat(parameters).Distinct().ToDictionary(local => local, _ => new List<Write>());

    /// <summary>What the calls pass for the parameters; none for one that is given up.</summary>
    public Dictionary<IrLocal, Interval> Given { get; } = parameters.ToDictionary(parameter => parameter, _ => Interval.None);

    /// <summary>What the function returns, by the intervals settled last; none before that, <see langword="null"/> where it need not be a whole number, or may be a <c>-0</c> something sees.</summary>
    public Interval? Returned {
      get {
        var returned = Interval.None;
        foreach (var write in this._returns)
          if ((this.IsSigned ? this.Argument(write.Value, write.Guards) : this.Of(write.Value, write.Guards)) is { } interval)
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

    /// <summary>The variables of which something may tell <c>-0</c> from 0.</summary>
    private IReadOnlySet<IrLocal> _signed = new HashSet<IrLocal>();

    /// <summary>The variables that hold the size of a block.</summary>
    private readonly IReadOnlyDictionary<IrLocal, IrExpr> _copies = counts.Copies(function);

    /// <summary>The variables a closure or a reference may write whenever it runs.</summary>
    private readonly HashSet<IrLocal> _shared = Shared(function.Body);

    /// <summary>What reads the zeros of the function.</summary>
    public CppZeroSigns Signs { get; } = CppZeroSigns.Of(function.Body, tests);

    /// <summary>Whether something may tell <c>-0</c> from 0 where the function returns it.</summary>
    public bool IsSigned { get; set; } = true;

    private Dictionary<IrLocal, Interval> _intervals = [];

    /// <summary>The strides of a variable, by the writes they are.</summary>
    private readonly Dictionary<Write, Stride> _strides = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables whose interval comes from how often their steps run.</summary>
    private readonly HashSet<IrLocal> _positions = [];

    /// <summary>The variables of which nothing else is known than that a double holds them.</summary>
    private readonly HashSet<IrLocal> _known = [];

    /// <summary>The trees of floats converted to an integer.</summary>
    private readonly List<Write> _converted = [];

    /// <summary>The loops around the statement being walked, from the outside in.</summary>
    private readonly List<Loop> _loops = [];

    /// <summary>How many loops were around the declaration of a variable in scope.</summary>
    private readonly Dictionary<IrLocal, int> _declared = [];

    /// <summary>The block of the statement being walked, and its place there.</summary>
    private (IrBlock Block, int Index) _at;

    private readonly Dictionary<IrLocal, IrLocal> _retyped = [];

    /// <summary>The function whose copy takes a call; <see langword="null"/> while the body is walked for what it writes.</summary>
    private Func<Site, Callee?>? _callees;

    /// <summary>Whether the function has a variable to look at, or may read a constant of the module.</summary>
    public bool HasFloats => this._writes.Count > 0 || constants.Count > 0 || this._isCounting || this._isAnySize;

    /// <summary>Whether the function reads a field that counts what a block holds.</summary>
    private readonly bool _isCounting = !counts.IsEmpty && IrTree.Nodes(function.Body).Any(node => node is IrFieldLoad load && (counts.Most(load.Field) is not null || counts.IsWhole(load.Field)));

    /// <summary>Whether the function makes an integer of any size of a float.</summary>
    private readonly bool _isAnySize = IrTree.Nodes(function.Body).Any(IsOfAnySize);

    /// <summary>Finds what is written where, and the calls.</summary>
    public void Walk() => this.Block(function.Body, []);

    /// <summary>What an argument may be, by the intervals settled last; <see langword="null"/> where it need not be a whole number, or may be <c>-0</c>.</summary>
    public Interval? Argument(IrExpr argument, IReadOnlyList<Guard> guards) => this.NegativeZero(argument, guards) ? null : this.Of(argument, guards);

    /// <summary>The integer a parameter became; <see langword="null"/> where it stays a float.</summary>
    public IrLocal? Retyped(IrLocal parameter) => this._retyped.GetValueOrDefault(parameter);

    /// <summary>
    /// Chooses the variables that become integers: the counters, and those read as integers, the parameters among them,
    /// both themselves or through other variables, the arguments of parameters that are integers, and with them all
    /// the variables they start from, step by and are compared with. The functions whose results they hold, or that are
    /// read as integers themselves, are <see cref="Wanted"/>.
    /// </summary>
    /// <param name="passed">The arguments of parameters that are integers.</param>
    /// <returns>Whether that chose any more than the last time.</returns>
    public bool Choose(IEnumerable<IrExpr> passed) {
      var before = this._retyped.Count + this.Wanted.Count;
      // Being stepped is no reason where the time alone bounds a variable: one only added to a float would be converted in every pass.
      var pending = new Queue<IrLocal>(this._intervals.Keys.Where(local => most is null && this._writes[local].Any(write => write.Guards.Any(guard => guard.Local == local) && this.Leaves(write.Value).Contains(local))));
      var trees = this._converted.Where(tree => this.Of(tree.Value, tree.Guards) is not null).Select(tree => tree.Value).Concat(passed);
      foreach (var tree in this.Result is null ? trees : trees.Concat(this._returns.Select(write => write.Value)))
        Read(tree);

      while (pending.TryDequeue(out var local)) {
        if (this._retyped.ContainsKey(local) || local.Type.IsInteger || !this._intervals.TryGetValue(local, out var interval))
          continue;

        this._retyped[local] = this.Named(local.Name, Held(interval));
        foreach (var write in this._writes[local])
          foreach (var read in write.Guards.Where(guard => guard.Local == local).Select(guard => guard.Bound).Append(write.Value))
            Read(read);
      }

      return this._retyped.Count + this.Wanted.Count > before;

      void Read(IrExpr tree) {
        foreach (var local in this.Leaves(tree))
          pending.Enqueue(local);
        this.Wanted.UnionWith(this.Made(tree).Select(call => Site.Of(call, [])!.Function));
      }
    }

    /// <summary>The integer type that holds an interval.</summary>
    public static IrType Held(Interval interval) => interval.Fits ? IrType.I32 : IrType.I64;

    /// <summary>The function with the variables chosen made integers, and the calls that pass integers calling what takes them.</summary>
    /// <param name="callees">The function a call goes to; <see langword="null"/> for a call that stays.</param>
    public IrFunction Lowered(Func<Site, Callee?> callees) {
      if (this._retyped.Count == 0 && this.Result is null && !this._isCounting && !this._isAnySize && !this._converted.Any(tree => this.IsConstant(tree.Value) || (this.Counts(tree.Value) && this.Of(tree.Value, tree.Guards) is not null)) && this.Sites.All(site => callees(site) is null))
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
      if (Site.Of(expression, guards) is not { } site || tests.Contains(site.Function))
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
    private IEnumerable<IrLocal> Leaves(IrExpr expression) => expression switch {
      IrLocalRef reference => [reference.Local],
      IrStep { Target: IrLocalRef stepped } => [stepped.Local],
      IrBind bind => [bind.Local],
      IrBinary { Type.Kind: IrTypeKind.F64 } binary => this.Leaves(binary.Left).Concat(this.Leaves(binary.Right)),
      IrConditional { Type.Kind: IrTypeKind.F64 } choice => this.Leaves(choice.WhenTrue).Concat(this.Leaves(choice.WhenFalse)),
      IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Type.Kind: IrTypeKind.F64, Arguments: [var first, var second] } => this.Leaves(first).Concat(this.Leaves(second)),
      _ when this.Rounded(expression) is { } whole => this.Leaves(whole),
      _ => []
    };

    /// <summary>The calls a tree of floats is made of itself.</summary>
    private IEnumerable<IrExpr> Made(IrExpr expression) => expression switch {
      _ when this.Rounded(expression) is { } whole => this.Made(whole),
      IrCall { Type.Kind: IrTypeKind.F64 } or IrMethodCall { Type.Kind: IrTypeKind.F64 } => [expression],
      IrBinary { Type.Kind: IrTypeKind.F64 } binary => this.Made(binary.Left).Concat(this.Made(binary.Right)),
      IrConditional { Type.Kind: IrTypeKind.F64 } choice => this.Made(choice.WhenTrue).Concat(this.Made(choice.WhenFalse)),
      IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Type.Kind: IrTypeKind.F64, Arguments: [var first, var second] } => this.Made(first).Concat(this.Made(second)),
      _ => []
    };

    /// <summary>What <c>trunc</c> and <c>floor</c> round and what a test for a fraction gives back, which a whole number is itself; <see langword="null"/> for any other expression.</summary>
    private IrExpr? Rounded(IrExpr expression) => expression switch {
      IrIntrinsic { Op: IrIntrinsicOp.Truncate or IrIntrinsicOp.Floor, Type.Kind: IrTypeKind.F64, Arguments: [var rounded] } => rounded,
      IrCall { Arguments: [var tested] } call when tests.Contains(call.Function) => tested,
      _ => null
    };

    /// <summary>The division whose result <c>floor</c> or <c>trunc</c> cuts to a whole number (#4506); <see langword="null"/> for any other expression.</summary>
    private static IrBinary? Quotient(IrExpr expression) => expression is IrIntrinsic { Op: IrIntrinsicOp.Truncate or IrIntrinsicOp.Floor, Type.Kind: IrTypeKind.F64, Arguments: [IrBinary { Op: IrBinaryOp.Divide } division] } ? division : null;

    /// <summary>A variable of a type under a name the function has no variable of that type for.</summary>
    private IrLocal Named(string name, IrType type) {
      var taken = function.Parameters.Concat(function.Locals).Concat(this._retyped.Values).ToHashSet();
      var local = new IrLocal(name, type);
      for (var number = 2; taken.Contains(local); ++number)
        local = new IrLocal($"{name}${number}", type);
      return local;
    }

    // ---- The intervals --------------------------------------------------------------------------

    /// <summary>Finds the intervals; a variable with a value that has none, that may be <c>-0</c> where something sees it or that still grows is given up, and the rest settle again.</summary>
    public void Settle() {
      this._signed = this.Signs.Seen(this.IsSigned);
      this._positions.Clear();
      this._known.Clear();
      var open = this._writes.Keys.Where(local => !this._pinned.Contains(local) && (this.Given.ContainsKey(local) || !parameters.Contains(local))).ToHashSet();
      while (open.Count > 0) {
        this._intervals = open.Concat(this._known).ToDictionary(local => local, this.First);
        var leaving = new HashSet<IrLocal>();
        for (var round = 0; leaving.Count == 0; ++round) {
          var growing = new HashSet<IrLocal>();
          foreach (var local in open)
            foreach (var write in this._writes[local].Where(write => !this._positions.Contains(local) || !this._strides.ContainsKey(write)))
              if (this.Reached(local, write) is not { } interval || (this._signed.Contains(local) && this.NegativeZero(write.Value, write.Guards))) {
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

          if (leaving.Count == 0 && growing.Count == 0)
            return;
          if (round == Rounds)
            leaving.UnionWith(growing);
        }

        // What no condition bounds may still be bounded by how often its steps run.
        var positions = leaving.Where(local => !this._positions.Contains(local) && this._writes[local].Any(this._strides.ContainsKey)).ToList();
        this._positions.UnionWith(positions);
        if (positions.Count == 0) {
          open.ExceptWith(leaving);
          this._known.UnionWith(leaving.Where(exact.Contains));
        }
      }

      this._intervals = this._known.ToDictionary(local => local, this.First);
    }

    /// <summary>What a variable holds before anything is written to it: what the calls pass for a parameter. Of one that is known to be exact alone it is all there is to say.</summary>
    private Interval First(IrLocal local) => this._known.Contains(local) ? _exact : this.Given.TryGetValue(local, out var given) ? given : Interval.None;

    /// <summary>
    /// The interval of a value written. A step that grows its variable is taken to go on up to what its guards let
    /// it: one step a round would never reach a length.
    /// </summary>
    private Interval? Reached(IrLocal local, Write write) {
      var before = this._intervals[local];
      var first = this.Of(write.Value, write.Guards);
      if (first is not { IsNone: false } next || before.IsNone)
        return first;

      // The second try leaves room for the sum a remainder is taken of, (p + 1) % 72.
      var half = (Int128)Limit / 2;
      var reached = To((Int128)Limit - 1) ?? (To(half) is { } inside && inside.Low > -half && inside.High < half ? inside : null);
      this._intervals[local] = before;
      // Nothing stops it: it grows by its steps until the rounds are over.
      return (reached ?? next).With(next);

      Interval? To(Int128 far) {
        this._intervals[local] = new(next.Low < before.Low ? -far : before.Low, next.High > before.High ? far : before.High);
        return this.Of(write.Value, write.Guards);
      }
    }

    /// <summary>
    /// The interval of a position: the values written to it otherwise, moved by every step as often as the loops
    /// since its declaration repeat it. <see langword="null"/> where nothing says how often, or it gets too far.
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
          if ((this.Passes(loop) ?? most) is not { } passes)
            return null;
          else
            // However many loops are around it, the time for its passes is the same.
            times = Int128.Min(times * passes, most ?? (Int128)Limit);

        if (by.IsNone)
          continue;

        var (low, high) = stride.Down ? (-by.High, -by.Low) : (by.Low, by.High);
        down += times * Int128.Min(low, 0);
        up += times * Int128.Max(high, 0);
      }

      return from.IsNone ? before : from.Low + down > -(Int128)Limit && from.High + up < (Int128)Limit ? before.With(new(from.Low + down, from.High + up)) : null;
    }

    /// <summary>The most passes a loop makes; <see langword="null"/> where nothing says.</summary>
    private Int128? Passes(Loop loop) {
      Int128? least = null;
      foreach (var (guard, start, by) in loop.Courses) {
        if (this._pinned.Contains(guard.Local) || this.Of(start, []) is not { } from || this.Of(guard.Bound, []) is not { } bound)
          continue;

        // Counted down is counted up with the signs turned.
        var up = guard.Op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual;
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
      // Inside ±2^53 no partial result wraps, so the integers compute what the floats would.
      { Type.Kind: IrTypeKind.I64 } when most is null => null,
      IrConst { Type.Kind: IrTypeKind.I64 } constant => Interval.Exact(constant.Value, constant.Value),
      { Type.Kind: IrTypeKind.F64 } when Number(expression, constants) is { } value => Math.Abs(value) < Limit && Math.Truncate(value) == value ? new((Int128)value, (Int128)value) : null,
      IrConst { Type: { IsInteger: true, Bits: <= 32 } } constant => new(constant.Value, constant.Value),
      IrLocalRef { Type.Kind: IrTypeKind.F64 or IrTypeKind.I64 } reference => this._intervals.TryGetValue(reference.Local, out var interval) ? this.Guarded(reference.Local, interval, guards) : null,
      // The value from before a step or behind it, both among those the variable holds.
      IrStep { Type.Kind: IrTypeKind.F64 or IrTypeKind.I64, Target: IrLocalRef stepped } => this._intervals.TryGetValue(stepped.Local, out var held) ? this.Guarded(stepped.Local, held, guards) : null,
      IrBind { Type.Kind: IrTypeKind.F64 or IrTypeKind.I64 } bind => this._intervals.ContainsKey(bind.Local) ? this.Of(bind.Value, guards) : null,
      IrFieldLoad { Type.Kind: IrTypeKind.I64 } load when counts.IsWhole(load.Field) => new(-CppWholeFields.Farthest, CppWholeFields.Farthest),
      // A whole number is itself in either type.
      IrConvert { Type.Kind: IrTypeKind.F64 or IrTypeKind.I64, Operand: { Type.Kind: IrTypeKind.F64 or IrTypeKind.I64 } operand } => this.Of(operand, guards),
      IrConvert { Type.Kind: IrTypeKind.F64 or IrTypeKind.I64, Operand: { Type: { IsInteger: true, Bits: <= 32 } } operand } => this.Ranged(expression, this.Whole(operand, guards)),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Type.Kind: IrTypeKind.F64 or IrTypeKind.I64 } sum
        => this.Of(sum.Left, guards) is { } left && this.Of(sum.Right, guards) is { } right ? this.Summed(sum, left, right, guards) : null,
      IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Type.Kind: IrTypeKind.F64 or IrTypeKind.I64, Arguments: [var first, var second] } nearer
        => this.Of(first, guards) is { } one && this.Of(second, guards) is { } two ? Interval.Nearer(nearer.Op, one, two) : null,
      IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 or IrTypeKind.I64 } binary
        => this.Of(binary.Left, guards) is { } left && this.Of(binary.Right, guards) is { } right ? Interval.Of(binary.Op, left, right) : null,
      IrConditional { Type.Kind: IrTypeKind.F64 or IrTypeKind.I64 } choice when this.Taken(choice, guards) is { } taken => this.Of(taken, guards),
      IrConditional { Type.Kind: IrTypeKind.F64 or IrTypeKind.I64 } choice
        => this.Of(choice.WhenTrue, this.Behind(choice.Condition, guards, choice.WhenTrue)) is { } chosen && this.Of(choice.WhenFalse, this.Unless(choice, guards)) is { } other ? chosen.With(other) : null,
      // Below 2^53 a double rounds no quotient up to the next whole number.
      _ when Quotient(expression) is { } quotient
        => this.Of(quotient.Left, guards) is { } divided && this.Of(quotient.Right, guards) is { } by ? divided.IsNone || by.IsNone ? Interval.None : divided.Low >= 0 && by.Low > 0 ? new(divided.Low / by.High, divided.High / by.Low) : null : null,
      _ when this.Rounded(expression) is { } whole => this.Of(whole, guards),
      IrCall { Type.Kind: IrTypeKind.F64 } or IrMethodCall { Type.Kind: IrTypeKind.F64 } => Site.Of(expression, guards) is { } site ? results(this, site) : null,
      { Type: { IsInteger: true, Bits: <= 32 } } => this.Whole(expression, guards),
      _ => null
    };

    /// <summary>What is left of the interval of a float made of an integer by the ranges of the variables where it stands (#4489).</summary>
    private Interval Ranged(IrExpr number, Interval interval) => ranges?.Of(number) is { } range && !interval.IsNone && Int128.Max(range.Min, interval.Low) is var low && Int128.Min(range.Max, interval.High) is var high && low <= high ? new(low, high) : interval;

    /// <summary>The interval of an integer: a number, a length, a whole number converted, what a mask leaves, or any value of its type.</summary>
    private Interval Whole(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      IrConst constant => new(constant.Value, constant.Value),
      IrConstRef or IrGlobalRef when Number(expression, constants) is { } value => new((Int128)value, (Int128)value),
      IrFieldLoad load when counts.Most(load.Field) is { } most => new(0, most),
      IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength } or IrCollection { Op: IrCollectionOp.ListCount } => new(0, int.MaxValue),
      IrConvert { Operand.Type.Kind: IrTypeKind.F64 } conversion when this.Held(conversion, guards) is { } held => held,
      // The bits a mask leaves: x & 255.
      IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: >= 0 } mask } => new(0, mask.Value),
      IrBinary { Op: IrBinaryOp.And, Left: IrConst { Value: >= 0 } mask } => new(0, mask.Value),
      _ => Values(expression.Type)
    };

    /// <summary>
    /// The interval of a sum or a difference (#4468). Where <c>y &lt; x</c> still holds, <c>x - y</c> is not negative, and so
    /// is what fits a block; where <c>t &lt;= x - y</c> does, <c>y + t</c> is at most <c>x</c>.
    /// </summary>
    private Interval? Summed(IrBinary sum, Interval left, Interval right, IReadOnlyList<Guard> guards) {
      if (left.IsNone || right.IsNone)
        return Interval.None;

      Int128 low, high;
      if (sum.Op == IrBinaryOp.Add) {
        (low, high) = (left.Low + right.Low, left.High + right.High);
        foreach (var most in new[] { this.Most(sum.Left, sum.Right, guards, []), this.Most(sum.Right, sum.Left, guards, []) })
          high = Int128.Min(high, most ?? high);
      } else {
        (low, high) = (left.Low - right.High, left.High - right.Low);
        if (this.Least(sum, guards) is { } least)
          low = Int128.Max(low, least);
      }

      return low > high ? Interval.None : Interval.Exact(low, high);
    }

    /// <summary>The least a difference is by a comparison of its sides that still holds; <see langword="null"/> where there is none.</summary>
    private int? Least(IrBinary difference, IReadOnlyList<Guard> guards) {
      if (counts.IsRoom(difference.Left, difference.Right, this._copies))
        return 0;

      int? least = null;
      foreach (var guard in guards.Where(guard => guard.IsNow))
        if ((difference.Right is IrLocalRef right && right.Local == guard.Local && guard.Op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual && guard.Bound.Equals(difference.Left))
          || (difference.Left is IrLocalRef left && left.Local == guard.Local && guard.Op is IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual && guard.Bound.Equals(difference.Right)))
          least = Math.Max(least ?? 0, guard.Op is IrBinaryOp.Less or IrBinaryOp.Greater ? 1 : 0);
      return least;
    }

    /// <summary>The most a sum is by a variable known to be at most a number without the other part; <see langword="null"/> where none is.</summary>
    private Int128? Most(IrExpr part, IrExpr other, IReadOnlyList<Guard> guards, HashSet<IrLocal> asked) {
      if (part is not IrLocalRef { Local: var local } || !asked.Add(local))
        return null;

      Int128? most = null;
      foreach (var guard in guards.Where(guard => guard is { IsNow: true, Op: IrBinaryOp.Less or IrBinaryOp.LessOrEqual } && guard.Local == local)) {
        var bound = guard.Bound is IrBinary { Op: IrBinaryOp.Subtract } difference && difference.Right.Equals(other) ? this.Of(difference.Left, []) is { IsNone: false } whole ? whole.High : null : this.Most(guard.Bound, other, guards, asked);
        if (bound is { } high && high - (guard.Op == IrBinaryOp.Less ? 1 : 0) is var reached)
          most = Int128.Min(most ?? reached, reached);
      }

      return most;
    }

    private static Interval Values(IrType type) => type.IsSigned ? new(-((Int128)1 << (type.Bits - 1)), ((Int128)1 << (type.Bits - 1)) - 1) : new(0, ((Int128)1 << type.Bits) - 1);

    /// <summary>The interval of a whole number converted to an integer type that holds it; <see langword="null"/> where it may not.</summary>
    private Interval? Held(IrConvert conversion, IReadOnlyList<Guard> guards)
      => this.Of(conversion.Operand, guards) is { IsNone: false } held && Values(conversion.Type).With(held) == Values(conversion.Type) ? held : null;

    /// <summary>The side of a choice a comparison of whole numbers always takes; <see langword="null"/> where it may be either.</summary>
    private IrExpr? Taken(IrConditional choice, IReadOnlyList<Guard> guards)
      => this._isCounting && choice.Condition is IrBinary { Op: >= IrBinaryOp.Less and <= IrBinaryOp.GreaterOrEqual } comparison && this.Of(comparison.Left, guards) is { } left && this.Of(comparison.Right, guards) is { } right
        && Decided(comparison.Op, left, right) is { } answer && this.Idle(comparison.Left, guards) && this.Idle(comparison.Right, guards) ? answer ? choice.WhenTrue : choice.WhenFalse : null;

    /// <summary>Whether an expression with an interval does nothing and never traps.</summary>
    private bool Idle(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      // The object of a method is never null.
      IrFieldLoad { Target: IrLocalRef { Local: var owner } } => owner == receiver,
      _ when this.Rounded(expression) is { } rounded => this.Idle(rounded, guards),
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

    /// <summary>Whether a tree of whole numbers may be <c>-0</c>, which no integer is; a variable with an interval never is where something sees it.</summary>
    private bool NegativeZero(IrExpr expression, IReadOnlyList<Guard> guards) {
      if (Number(expression, constants) is { } value)
        return value == 0 && double.IsNegative(value);
      if (expression is IrBind bind)
        return this.NegativeZero(bind.Value, guards);
      if (this.Rounded(expression) is { } whole)
        return this.NegativeZero(whole, guards);
      if (expression is IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var second] })
        return this.NegativeZero(first, guards) || this.NegativeZero(second, guards);
      if (expression is IrConditional choice)
        return this.Taken(choice, guards) is { } taken ? this.NegativeZero(taken, guards) : this.NegativeZero(choice.WhenTrue, this.Behind(choice.Condition, guards, choice.WhenTrue)) || this.NegativeZero(choice.WhenFalse, this.Unless(choice, guards));
      if (expression is not IrBinary { Type.Kind: IrTypeKind.F64 } binary)
        return false;
      if (this.NegativeZero(binary.Left, guards) || this.NegativeZero(binary.Right, guards))
        return true;

      if (binary.Op == IrBinaryOp.Remainder)
        return this.Of(binary.Left, guards) is { } dividend && dividend.Low < 0;

      // Only a product of zero and a negative number is left: 0 + 0 and 0 - 0 are +0.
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
      if (binary.Left is IrLocalRef left && of(left.Local))
        guards.Add(new(left.Local, binary.Op, binary.Right));
      if (binary.Right is IrLocalRef right && of(right.Local))
        guards.Add(new(right.Local, other, binary.Left));
      if (Apart(binary.Left, binary.Right) is var (sum, rest) && of(sum))
        guards.Add(new(sum, binary.Op, rest));
      if (Apart(binary.Right, binary.Left) is var (added, least) && of(added))
        guards.Add(new(added, other, least));
      return guards;
    }

    /// <summary>
    /// The variable a side of a comparison adds a constant to, and what that leaves of the other side: <c>p + 3 &lt; n</c> is
    /// <c>p &lt; n - 3</c>. In 32 bits the sum may wrap, and with a constant no double holds.
    /// </summary>
    private static (IrLocal Local, IrExpr Bound)? Apart(IrExpr side, IrExpr other) => side is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Type.Kind: IrTypeKind.F64 or IrTypeKind.I64, Left: IrLocalRef { Local: var local }, Right: var by } sum && Constant(by) is { } constant && Interval.Exact(constant, constant) is not null
      ? (local, new IrBinary(sum.Op == IrBinaryOp.Add ? IrBinaryOp.Subtract : IrBinaryOp.Add, other, by)) : null;

    /// <summary>What holds where a condition does and none of the code behind it writes the variable; the test of an index says it of the variable it writes the index to.</summary>
    private IReadOnlyList<Guard> Behind(IrExpr condition, IReadOnlyList<Guard> guards, params IrExpr[] behind) {
      var all = behind.Append(condition).SelectMany(Written).ToList();
      if (condition is IrBinary binary && this.IndexTest(binary) is { Computed: IrBind bind })
        all.Remove(bind.Local);
      var written = all.ToHashSet();
      return [.. guards, .. this.Holding(condition).Where(guard => !written.Contains(guard.Local)).Select(guard => this.Now(guard, written, field => behind.Append(condition).Any(part => counts.MayWrite(part, field))))];
    }

    /// <summary>What holds in the other side of a choice: the opposite of a comparison, which no NaN takes part in where both of its sides are whole numbers.</summary>
    private IReadOnlyList<Guard> Unless(IrConditional choice, IReadOnlyList<Guard> guards) => choice.Condition is IrBinary { Op: >= IrBinaryOp.Less and <= IrBinaryOp.GreaterOrEqual } comparison
      ? this.Behind(comparison with {
        Op = comparison.Op switch {
          IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
          IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
          IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
          _ => IrBinaryOp.Less
        }
      }, guards, choice.WhenFalse)
      : guards;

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
      (IrLocal Local, double By)? sum = index switch {
        IrLocalRef reference => (reference.Local, 0),
        IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef left, Right: IrConst added } => (left.Local, Number(added)),
        IrBinary { Op: IrBinaryOp.Add, Left: IrConst added, Right: IrLocalRef right } => (right.Local, Number(added)),
        IrBinary { Op: IrBinaryOp.Subtract, Left: IrLocalRef left, Right: IrConst taken } => (left.Local, -Number(taken)),
        _ => null
      };
      if (sum is not var (local, by))
        yield break;

      yield return new(local, IrBinaryOp.GreaterOrEqual, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(-by)));
      yield return new(local, IrBinaryOp.Less, new IrBinary(IrBinaryOp.Subtract, new IrConvert(IrType.F64, length), new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(by))));

      static double Number(IrConst constant) => BitConverter.Int64BitsToDouble(constant.Value);
    }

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
      return [.. this.Holding(condition).Where(guard => !written.Contains(guard.Local)).Select(guard => this.Now(guard, written, field => counts.MayWrite(condition, field) || (body is not null && counts.MayWrite(body, field))))];
    }

    /// <summary>A comparison just made, whose bound is what it was compared with as long as nothing writes what it reads.</summary>
    private Guard Now(Guard guard, IReadOnlySet<IrLocal> written, Func<IrField, bool> writes)
      => guard with { IsNow = guard.Bound is not IrConst && this.IsKept(guard.Bound, written, writes) };

    /// <summary>The comparisons in or behind a statement, those whose bound it writes to marked as ones of any value the bound ever has.</summary>
    /// <param name="guards">The comparisons.</param>
    /// <param name="statement">The statement.</param>
    /// <param name="inside">Whether they are for its expressions and blocks: an assignment writes behind its value, and each statement of a block or a branch by itself.</param>
    private IReadOnlyList<Guard> Still(IReadOnlyList<Guard> guards, IrStmt statement, bool inside) {
      if (!guards.Any(guard => guard.IsNow))
        return guards;

      var isStraight = inside && statement is IrIf or IrBlock or IrDeclare or IrAssign or IrFieldStore or IrStore;
      IReadOnlyList<IrStmt> all = isStraight ? [.. IrTree.Expressions(statement).Select(expression => new IrExprStmt(expression))] : [statement];
      var written = WrittenOrDeclared(all).ToHashSet();
      return [.. guards.Select(guard => guard.IsNow && !this.IsKept(guard.Bound, written, field => all.Any(part => counts.MayWrite(part, field))) ? guard with { IsNow = false } : guard)];
    }

    /// <summary>Whether an expression gives what it gave before some writes: it reads variables only this function writes, counts of what a block holds, and nothing else.</summary>
    private bool IsKept(IrExpr expression, IReadOnlySet<IrLocal> written, Func<IrField, bool> writes) => expression switch {
      IrConst => true,
      IrLocalRef reference => !written.Contains(reference.Local) && !this._shared.Contains(reference.Local),
      IrFieldLoad { Target: IrLocalRef } load => counts.Most(load.Field) is not null && this.IsKept(load.Target, written, writes) && !writes(load.Field),
      IrConvert or IrBinary => IrTree.Operands(expression).All(operand => this.IsKept(operand, written, writes)),
      _ => false
    };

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
        : [.. guards.Where(guard => !gone.Contains(guard.Local)).Select(guard => Moved(guard, steps[guard.Local].Count(step => !step.Increment), steps[guard.Local].Count(step => step.Increment)))];
    }

    /// <summary>What still holds behind a statement: that which holds in it, but of a variable it assigns or its blocks write; a step by a constant moves the bound.</summary>
    private static IReadOnlyList<Guard> After(IrStmt statement, IReadOnlyList<Guard> guards) {
      if (guards.Count == 0 || Written(IrBodies.Statements(new IrBlock([statement]))).ToList() is not { Count: > 0 } written)
        return guards;
      if (written.Count == 1 && Stepped(statement) is var (local, by, down) && Constant(by) is { } amount)
        return [.. guards.Select(guard => guard.Local != local ? guard : guard with { Bound = Plus(guard.Bound, down ? -amount : amount) })];

      var inner = statement is IrBlock block ? [block] : IrTree.Blocks(statement);
      var gone = inner.SelectMany(nested => Written(IrBodies.Statements(nested))).Concat(statement switch {
        IrDeclare declaration => [declaration.Local],
        IrAssign assignment => [assignment.Local],
        _ => Enumerable.Empty<IrLocal>()
      }).ToHashSet();
      return [.. Kept(statement, guards).Where(guard => !gone.Contains(guard.Local))];
    }

    /// <summary>What the smaller of two numbers leaves in a variable: at most each of them.</summary>
    private IEnumerable<Guard> Below(IrStmt statement) => statement switch {
      IrDeclare { Local: var local, Initializer: IrIntrinsic { Op: IrIntrinsicOp.Min, Type.Kind: IrTypeKind.F64 } least } => this.AtMost(local, least),
      IrAssign { Local: var local, Value: IrIntrinsic { Op: IrIntrinsicOp.Min, Type.Kind: IrTypeKind.F64 } least } => this.AtMost(local, least),
      _ => []
    };

    private IEnumerable<Guard> AtMost(IrLocal local, IrIntrinsic least) {
      var written = Written(least).Append(local).ToHashSet();
      return least.Arguments.Where(argument => !IrTree.Nodes(argument).Any(node => node is IrLocalRef reference && written.Contains(reference.Local)))
        .Select(argument => this.Now(new(local, IrBinaryOp.LessOrEqual, argument), written, field => counts.MayWrite(least, field)));
    }

    /// <summary>What a remainder leaves in a variable: <c>p &lt; 64</c> and <c>p &gt; -64</c> behind <c>p = p % 64</c>.</summary>
    private IEnumerable<Guard> Behind(IrStmt statement) {
      if (statement is not (IrAssign { Value: IrBinary { Op: IrBinaryOp.Remainder } } or IrDeclare { Initializer: IrBinary { Op: IrBinaryOp.Remainder } }))
        return [];

      var (local, value) = statement is IrAssign assignment ? (assignment.Local, assignment.Value) : (((IrDeclare)statement).Local, ((IrDeclare)statement).Initializer!);
      return Number(((IrBinary)value).Right, constants) is { } divisor and > 0 and < Limit && Math.Truncate(divisor) == divisor
        ? [new(local, IrBinaryOp.Less, Bound(divisor)), new(local, IrBinaryOp.Greater, Bound(-divisor))]
        : [];

      static IrConst Bound(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));
    }

    /// <summary>A comparison of a variable that went down and up by so much at most.</summary>
    private static Guard Moved(Guard guard, int down, int up) {
      var by = guard.Op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual ? up : -down;
      return by == 0 ? guard : guard with { Bound = Plus(guard.Bound, by) };
    }

    private static IrBinary Plus(IrExpr bound, Int128 by) => new(IrBinaryOp.Add, bound, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits((double)by)));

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
      foreach (var guard in this.Holding(condition, local => local.Type is { IsInteger: true, Bits: <= 32 } or { Kind: IrTypeKind.F64 } || this._writes.ContainsKey(local)))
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
        guards = [.. this.Still(After(statement, guards), statement, false), .. this.Behind(statement), .. this.Below(statement)];
      }

      foreach (var (local, depth) in Enumerable.Reverse(outside))
        if (depth is { } earlier)
          this._declared[local] = earlier;
        else
          this._declared.Remove(local);

      return new IrBlock(statements);
    }

    private IrStmt Statement(IrStmt statement, IReadOnlyList<Guard> guards) {
      guards = this.Still(Kept(statement, guards), statement, true);
      switch (statement) {
        case IrBlock block:
          return this.Block(block, guards);
        case IrDeclare { Initializer: null } declaration:
          this.Writes(declaration.Local, new IrConst(IrType.F64, 0), guards);
          return this._retyped.TryGetValue(declaration.Local, out var unset) ? new IrDeclare(unset, null) : statement;
        case IrDeclare { Initializer: { } first } declaration:
          return new IrDeclare(this._retyped.GetValueOrDefault(declaration.Local, declaration.Local), this.Value(declaration.Local, first, guards));
        case IrAssign assignment:
          return new IrAssign(this._retyped.GetValueOrDefault(assignment.Local, assignment.Local), this.Value(assignment.Local, assignment.Value, guards, Stepped(statement)));
        case IrExprStmt { Expression: IrStep { Target: IrLocalRef { Local: var stepped } } step } when this._writes.ContainsKey(stepped):
          var next = this.Value(stepped, new IrBinary(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, step.Target, One(step.Type)), guards, Stepped(statement));
          return this._retyped.TryGetValue(stepped, out var counter) ? new IrAssign(counter, next) : statement;
        case IrExprStmt { Expression: IrStep { Target: IrLocalRef { Type.IsInteger: true } } }:
          return statement;
        case IrIf choice:
          return choice with {
            Condition = this.Expression(choice.Condition, guards),
            Then = this.Block(choice.Then, this.Behind(choice.Condition, guards)),
            Else = choice.Else is { } other ? this.Block(other, guards) : null
          };
        case IrReturn { Value: { Type.Kind: IrTypeKind.F64 } value }:
          if (this._callees is null)
            this._returns.Add(new(value, guards));
          return new IrReturn(this.Result is { } result ? this.Typed(value, result, guards) : this.Expression(value, guards));
        case IrStore store:
          return store with { Array = this.Expression(store.Array, guards), Index = this.Expression(store.Index, guards), Value = this.Expression(store.Value, guards) };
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
          return loop with {
            Condition = this.Condition(loop.Condition, guards),
            Body = this.Repeated(counted, loop.Body, [.. guards, .. this.Inside(loop.Condition, null)]),
            Step = this.Repeated(counted, loop.Step, [.. guards, .. this.Inside(loop.Condition, loop.Body)]),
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
      return As(type, whole);
    }

    private IrExpr Expression(IrExpr expression, IReadOnlyList<Guard> guards) {
      if (expression is IrConvert { Type: { IsInteger: true } or { IsBigInt: true }, Operand: { Type.Kind: IrTypeKind.F64 } number })
        this._converted.Add(new(number, guards));
      else if (expression is IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } wrapped] })
        this._converted.Add(new(wrapped, guards));

      if (this.Called(expression, guards) is { } called)
        return called.Type == expression.Type ? called : new IrConvert(expression.Type, called);

      switch (expression) {
        case IrLocalRef reference when this._retyped.TryGetValue(reference.Local, out var local):
          // Where the condition keeps it inside, an i64 is the i32 IrIntegralFloats takes as a leaf.
          IrExpr held = new IrLocalRef(local) { Origins = reference.Origins };
          if (local.Type != IrType.I32 && this.Of(reference, guards) is { Fits: true })
            held = new IrConvert(IrType.I32, held);
          return new IrConvert(IrType.F64, held);
        case IrStep { Target: IrLocalRef { Local: var stepped } } step when this._writes.ContainsKey(stepped):
          // What holds in the whole statement is one more than what holds in front of the last step.
          this.Writes(stepped, new IrBinary(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, step.Target, One(step.Type)), [.. guards.Select(guard => guard.Local == stepped ? Moved(guard, step.Increment ? 0 : -1, step.Increment ? -1 : 0) : guard)], (stepped, _one, !step.Increment));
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
          return IrTree.With(choice, [this.Expression(choice.Condition, guards), this.Expression(choice.WhenTrue, this.Behind(choice.Condition, guards, choice.WhenTrue)), this.Expression(choice.WhenFalse, this.Unless(choice, guards))]);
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
        case IrConvert { Type: { IsInteger: true, Bits: <= 32 } or { Kind: IrTypeKind.I64 }, Operand: { Type.Kind: IrTypeKind.F64 } operand } conversion when (this.IsConstant(operand) || this.Reads(guards, operand)) && this.Of(operand, guards) is not null:
          var inside = this.Held(conversion, guards) is not null;
          // A saturation of a number the type does not hold stays a float's.
          if (inside || conversion.Contract != IrConversion.Saturate)
            return this.Converted(operand, conversion.Type, inside ? IrConversion.Wrap : conversion.Contract, guards);
          break;
        case IrConvert { Type.IsInteger: true, Operand: IrConvert { Operand: { } operand } any } conversion when IsOfAnySize(any) && this.IsWhole(operand, guards):
          return this.Converted(operand, conversion.Type, conversion.Contract == IrConversion.Trap && this.Held(conversion with { Operand = operand }, guards) is null ? IrConversion.Trap : IrConversion.Wrap, guards);
        case IrConvert { Operand: var operand } when IsOfAnySize(expression) && this.IsWhole(operand, guards):
          return new IrConvert(expression.Type, this.Integer(operand, this.Computed(operand, guards), guards));
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } operand] } when (this.IsConstant(operand) || this.Reads(guards, operand)) && this.Of(operand, guards) is not null:
          return this.Converted(operand, expression.Type, IrConversion.Wrap, guards);
      }

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(operand => this.Expression(operand, guards))]);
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
    private bool Wide(IrExpr tree) => this.Leaves(tree).Any(local => this._retyped[local].Type == IrType.I64) || this.Made(tree).Any(call => this._callees!(Site.Of(call, [])!)!.Result == IrType.I64);

    /// <summary>A step of the integer a variable became.</summary>
    private static IrStep On(IrStep step, IrLocal local) => new(new IrLocalRef(local), step.Increment, step.Postfix, step.Trap) { Origins = step.Origins };

    /// <summary>Whether trees read variables and results that were floats and are integers, and no others.</summary>
    private bool Reads(IReadOnlyList<Guard> guards, params IrExpr[] trees) {
      if (this._callees is null)
        return false;

      var (locals, calls) = (trees.SelectMany(Leaves).ToList(), trees.SelectMany(Made).ToList());
      return (locals.Count + calls.Count > 0 || trees.Any(this.Counts)) && locals.All(this._retyped.ContainsKey) && calls.All(call => Site.Of(call, guards) is { } site && this._callees(site) is { Result: not null });
    }

    /// <summary>Whether a tree is one of whole numbers the integers compute, whatever they are read from.</summary>
    private bool IsWhole(IrExpr tree, IReadOnlyList<Guard> guards)
      => this._callees is not null && this.Of(tree, guards) is not null && this.Leaves(tree).All(this._retyped.ContainsKey) && this.Made(tree).All(call => Site.Of(call, guards) is { } site && this._callees(site) is { Result: not null });

    /// <summary>Whether a tree of floats reads a count itself, or a variable that is an integer already.</summary>
    private bool Counts(IrExpr tree) => tree switch {
      IrConvert { Type.Kind: IrTypeKind.F64, Operand: IrFieldLoad load } => counts.Most(load.Field) is not null || counts.IsWhole(load.Field),
      IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type.Kind: IrTypeKind.I64 } and (IrLocalRef or IrStep) } => most is not null,
      IrBinary { Type.Kind: IrTypeKind.F64 } or IrConditional { Type.Kind: IrTypeKind.F64 } or IrIntrinsic { Type.Kind: IrTypeKind.F64 } => IrTree.Operands(tree).Any(this.Counts),
      _ => false
    };

    /// <summary>A tree of whole numbers converted to an integer type.</summary>
    private IrExpr Converted(IrExpr tree, IrType type, IrConversion contract, IReadOnlyList<Guard> guards) {
      var whole = this.Integer(tree, this.Computed(tree, guards), guards);
      return As(type, whole, contract);
    }

    /// <summary>An integer in a type: itself where it has that type, a constant the type holds as that constant.</summary>
    private static IrExpr As(IrType type, IrExpr whole, IrConversion contract = IrConversion.Wrap)
      => whole.Type == type ? whole : whole is IrConst constant && Values(type).With(new(constant.Value, constant.Value)) == Values(type) ? new IrConst(type, constant.Value) : new IrConvert(type, whole, contract);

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
      return this.Of(expression, guards) is { Fits: true } && expression switch {
        IrBinary binary => Fits(binary.Left, guards) && Fits(binary.Right, guards),
        IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var second] } => Fits(first, guards) && Fits(second, guards),
        IrConditional choice when this.Taken(choice, guards) is { } taken => Fits(taken, guards),
        IrConditional choice => Fits(choice.WhenTrue, this.Behind(choice.Condition, guards, choice.WhenTrue)) && Fits(choice.WhenFalse, this.Unless(choice, guards)),
        _ when Quotient(expression) is { } quotient => Fits(quotient.Left, guards) && Fits(quotient.Right, guards),
        _ => this.Rounded(expression) is not { } whole || Fits(whole, guards)
      } ? IrType.I32 : IrType.I64;

      bool Fits(IrExpr part, IReadOnlyList<Guard> holding) => this.Computed(part, holding) == IrType.I32;
    }

    /// <summary>A tree of whole numbers as the same operations on integers of a type.</summary>
    private IrExpr Integer(IrExpr expression, IrType type, IReadOnlyList<Guard> guards) {
      IrExpr Typed(IrExpr value) => value.Type == type ? value : new IrConvert(type, value);
      return expression switch {
        // A constant of the module keeps its name where the integers compute with it: i * WORDS.
        _ when CppWholeNumbers.Number(expression, constants) is { } value
          && (expression is not (IrConvert or IrBinary) || !IrTree.Nodes(expression).Any(node => node is IrConstRef) || (expression is IrBinary whole && (this.Of(whole.Left, guards) is null || this.Of(whole.Right, guards) is null)))
          => new IrConst(type, (long)value),
        IrConvert conversion => Typed(this.Expression(conversion.Operand, guards)),
        IrLocalRef reference => Typed(new IrLocalRef(this._retyped[reference.Local]) { Origins = reference.Origins }),
        IrBind bind when this._retyped[bind.Local] is var kept => Typed(new IrBind(kept, this.Typed(bind.Value, kept.Type, guards))),
        _ when this.Rounded(expression) is { } rounded => this.Integer(rounded, type, guards),
        IrCall or IrMethodCall => Typed(this.Called(expression, guards)!),
        IrStep step => Typed(On(step, this._retyped[((IrLocalRef)step.Target).Local])),
        IrConditional choice when this.Taken(choice, guards) is { } taken => this.Integer(taken, type, guards),
        IrConditional choice => new IrConditional(this.Expression(choice.Condition, guards), this.Integer(choice.WhenTrue, type, this.Behind(choice.Condition, guards, choice.WhenTrue)), this.Integer(choice.WhenFalse, type, this.Unless(choice, guards))) { Origins = choice.Origins },
        IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var second] } nearer => new IrIntrinsic(nearer.Op, type, [this.Integer(first, type, guards), this.Integer(second, type, guards)]) { Origins = nearer.Origins },
        _ => new IrBinary(((IrBinary)expression).Op, this.Integer(((IrBinary)expression).Left, type, guards), this.Integer(((IrBinary)expression).Right, type, guards)) { Origins = expression.Origins }
      };
    }

  }

}
