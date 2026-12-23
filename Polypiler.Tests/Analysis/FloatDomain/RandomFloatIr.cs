using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Analysis;

/// <summary>
/// A seeded generator of small floating-point functions for the soundness tests of the float domain:
/// <c>f(f64 x, f64 y, i32 k)</c> with three <c>f64</c> variables and one <c>f32</c> one, straight-line
/// code, branches on ordered comparisons, <c>!=</c> and class tests, and bounded counting loops, over the
/// arithmetic, the conversions and the floating-point intrinsics the domain knows and some it does not.
/// The same seed gives the same function.
/// </summary>
internal sealed class RandomFloatIr {

  private static readonly IrBinaryOp[] _arithmetic = [IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.Divide, IrBinaryOp.Remainder];

  private static readonly IrBinaryOp[] _comparisons = [IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual];

  private static readonly IrIntrinsicOp[] _unary = [
    IrIntrinsicOp.Abs, IrIntrinsicOp.Sqrt, IrIntrinsicOp.Floor, IrIntrinsicOp.Ceiling, IrIntrinsicOp.Truncate, IrIntrinsicOp.RoundEven,
    IrIntrinsicOp.RoundAway, IrIntrinsicOp.RoundHalfUp, IrIntrinsicOp.Exp, IrIntrinsicOp.Cosh, IrIntrinsicOp.Acos, IrIntrinsicOp.Sin
  ];

  private static readonly IrIntrinsicOp[] _binary = [
    IrIntrinsicOp.Min, IrIntrinsicOp.Max, IrIntrinsicOp.MinNumber, IrIntrinsicOp.MaxNumber, IrIntrinsicOp.MinMagnitude, IrIntrinsicOp.MaxMagnitude,
    IrIntrinsicOp.CopySign, IrIntrinsicOp.Hypot
  ];

  private static readonly IrIntrinsicOp[] _tests = [IrIntrinsicOp.IsNaN, IrIntrinsicOp.IsInfinity, IrIntrinsicOp.IsFinite, IrIntrinsicOp.IsNegative, IrIntrinsicOp.IsNormal, IrIntrinsicOp.IsSubnormal, IrIntrinsicOp.IsInteger];

  /// <summary>The numbers of every class the constants and inputs are drawn from.</summary>
  public static readonly double[] Grid = [
    double.NaN, double.NegativeInfinity, double.PositiveInfinity, -double.MaxValue, double.MaxValue, -1, 1, -2.2250738585072014E-308, 2.2250738585072014E-308,
    -double.Epsilon, double.Epsilon, -0.0, 0.0, -0.5, 0.5, 2.5, -3, 255, 1e300, -1e-310, 3.4028234663852886E+38, 1e39
  ];

  private readonly Random _random;
  private readonly List<IrLocal> _parameters = [new("x", IrType.F64), new("y", IrType.F64), new("k", IrType.I32)];
  private readonly List<IrLocal> _variables = [new("v0", IrType.F64), new("v1", IrType.F64), new("v2", IrType.F64)];
  private readonly IrLocal _single = new("s", IrType.F32);
  private readonly List<IrLocal> _counters = [];

  private RandomFloatIr(int seed) => this._random = new Random(seed);

  /// <summary>A function named <c>f</c> that returns <c>v0</c>.</summary>
  public static IrFunction Generate(int seed) => new RandomFloatIr(seed).Function();

  /// <summary>The inputs of a run: <c>x</c> and <c>y</c> from the grid or random bit patterns, <c>k</c> an edge or a random integer.</summary>
  public static IEnumerable<object[]> Inputs(int seed, int count) {
    var random = new Random(seed);
    double Number() => random.Next(4) == 0 ? BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)) : Grid[random.Next(Grid.Length)];
    int[] edges = [int.MinValue, -1, 0, 1, 255, int.MaxValue];
    for (var index = 0; index < count; ++index)
      yield return [Number(), Number(), random.Next(2) == 0 ? edges[random.Next(edges.Length)] : random.Next(int.MinValue, int.MaxValue)];
  }

  private IrFunction Function() {
    var body = new List<IrStmt>();
    foreach (var variable in this._variables)
      body.Add(new IrDeclare(variable, this.Expression(2, body.Count)));

    body.Add(new IrDeclare(this._single, new IrConvert(IrType.F32, this.Expression(1, this._variables.Count), IrConversion.Wrap)));
    body.AddRange(this.Statements(6, 2, false));
    body.Add(new IrReturn(new IrLocalRef(this._variables[0])));
    return new IrFunction("f", true, IrType.F64, this._parameters, [.. this._variables, this._single, .. this._counters], new IrBlock(body));
  }

  private List<IrStmt> Statements(int count, int depth, bool inLoop) {
    var statements = new List<IrStmt>();
    for (var index = 0; index < count; ++index)
      switch (this._random.Next(depth > 0 ? 11 : 7)) {
        case < 5:
          statements.Add(new IrAssign(this.Pick(this._variables), this.Expression(2, this._variables.Count + 1)));
          break;
        case 5:
          statements.Add(new IrAssign(this._single, this._random.Next(2) == 0
            ? new IrBinary(_arithmetic[this._random.Next(4)], new IrLocalRef(this._single), new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, this.Number())))
            : new IrConvert(IrType.F32, this.Expression(1, this._variables.Count + 1), IrConversion.Wrap)));
          break;
        case 6 when inLoop:
          statements.Add(new IrIf(this.Condition(this._variables.Count + 1), new IrBlock([this._random.Next(2) == 0 ? new IrBreak() : new IrContinue()]), null));
          break;
        case 6:
          statements.Add(new IrAssign(this.Pick(this._variables), this.Constant()));
          break;
        case < 10:
          var then = this.Statements(this._random.Next(1, 3), depth - 1, inLoop);
          var otherwise = this._random.Next(2) == 0 ? null : new IrBlock(this.Statements(this._random.Next(1, 3), depth - 1, inLoop));
          statements.Add(new IrIf(this.Condition(this._variables.Count + 1), new IrBlock(then), otherwise));
          break;
        default:
          statements.AddRange(this.Loop(depth));
          break;
      }

    return statements;
  }

  private IEnumerable<IrStmt> Loop(int depth) {
    var counter = new IrLocal("i" + this._counters.Count, IrType.U32);
    this._counters.Add(counter);
    var body = this.Statements(this._random.Next(1, 3), depth - 1, true);
    var step = new IrAssign(counter, new IrBinary(IrBinaryOp.Add, new IrLocalRef(counter), new IrConst(IrType.U32, 1)));
    yield return new IrDeclare(counter, new IrConst(IrType.U32, 0));
    yield return new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(counter), new IrConst(IrType.U32, this._random.Next(0, 5))), new IrBlock(body), new IrBlock([step]));
  }

  private IrExpr Condition(int declared) {
    var condition = this._random.Next(5) switch {
      0 => new IrIntrinsic(_tests[this._random.Next(_tests.Length)], IrType.Bool, [this.Leaf(declared)]),
      _ => (IrExpr)new IrBinary(_comparisons[this._random.Next(_comparisons.Length)], new IrLocalRef(this.Pick([.. this._parameters.Take(2), .. this._variables.Take(declared)])),
        this._random.Next(2) == 0 ? this.Constant() : this.Leaf(declared))
    };
    return this._random.Next(6) switch {
      0 => new IrUnary(IrUnaryOp.LogicalNot, condition),
      1 => new IrBinary(IrBinaryOp.LogicalAnd, condition, this.Condition(declared)),
      _ => condition
    };
  }

  private IrExpr Expression(int depth, int declared) {
    if (depth == 0 || this._random.Next(4) == 0)
      return this.Leaf(declared);

    IrExpr Operand() => this.Expression(depth - 1, declared);
    return this._random.Next(9) switch {
      < 3 => new IrBinary(_arithmetic[this._random.Next(_arithmetic.Length)], Operand(), Operand()),
      3 => new IrUnary(IrUnaryOp.Negate, Operand()),
      4 => new IrIntrinsic(_unary[this._random.Next(_unary.Length)], IrType.F64, [Operand()]),
      5 => new IrIntrinsic(_binary[this._random.Next(_binary.Length)], IrType.F64, [Operand(), Operand()]),
      6 => new IrIntrinsic(IrIntrinsicOp.FusedMultiplyAdd, IrType.F64, [Operand(), Operand(), Operand()]),
      // The f32 variable is declared after the f64 ones; a count past them says it is.
      7 => this._random.Next(2) == 0 || declared <= this._variables.Count
        ? new IrConvert(IrType.F64, new IrLocalRef(this._parameters[2]), IrConversion.Wrap)
        : new IrConvert(IrType.F64, new IrLocalRef(this._single), IrConversion.Wrap),
      _ => new IrConditional(this.Condition(declared), Operand(), Operand())
    };
  }

  /// <summary>A constant, <c>x</c>, <c>y</c> or a variable declared already.</summary>
  private IrExpr Leaf(int declared) {
    var choices = this._parameters.Take(2).Concat(this._variables.Take(declared)).ToList();
    return this._random.Next(3) == 0 ? this.Constant() : new IrLocalRef(this.Pick(choices));
  }

  private double Number() => this._random.Next(3) == 0 ? this._random.Next(-4, 5) * 0.75 : Grid[this._random.Next(Grid.Length)];

  private IrConst Constant() => new(IrType.F64, IrOperators.Bits(IrType.F64, this.Number()));

  private IrLocal Pick(IReadOnlyList<IrLocal> locals) => locals[this._random.Next(locals.Count)];

}
