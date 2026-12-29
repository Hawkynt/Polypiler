using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Positions stepped by a rate (#4219): <c>for (; p + r &lt;= n; p += r)</c>. The condition is of a sum, the rate a variable of
/// few values, or both arms of an <c>if</c> check the index. The interpreter runs every module before and after. The
/// packages are run in <c>tests/features/lang/go/be-go-float-counters.feature</c>.
/// </summary>
[TestFixture]
public sealed class RatePositionTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _p = L("p", IrType.F64);
  private static readonly IrLocal _r = L("r", IrType.I32);
  private static readonly IrLocal _q = L("q", IrType.I32);
  private static readonly IrLocal _t = L("t", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.I32);

  private static readonly int[] _numbers = [0, 1, 3, 4, 16, 17, 100, 255, -1, -7];

  /// <summary>The number the module is only given, by what tells it from a whole one.</summary>
  private static readonly double[] _given = [6, 0, 2.5, -1, double.NaN];

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Minus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Subtract, left, right);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  /// <summary>A number read as an integer without a check, which would bound it.</summary>
  private static IrConvert Near(IrExpr value) => new(IrType.I32, value, IrConversion.Saturate);

  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  /// <summary>The number given, from 0 to 255: how much there is.</summary>
  private static IrConvert Size => Float(Bin(IrBinaryOp.And, R(_n), I(255)));

  /// <summary><c>s = s * 3 + value</c>, which tells the order and the values of the passes.</summary>
  private static IrAssign Sum(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), value));

  /// <summary>What ends a loop its condition does not: the 40th pass, which bounds nothing to the pass.</summary>
  private static IrStmt[] Ending => [new IrAssign(_k, Add(R(_k), I(1))), new IrIf(Bin(IrBinaryOp.Greater, R(_k), I(40)), Block(new IrBreak()), null)];

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_n, _x], [new IrDeclare(_s, I(0)), new IrDeclare(_k, I(0)), .. body, new IrReturn(R(_s))])]);

  /// <summary>A position from a number on, stepped at the end of a loop, and read behind it.</summary>
  private static IrStmt[] Loop(double first, IrExpr condition, IrExpr by, params IrStmt[] body)
    => [new IrDeclare(_p, F64(first)), new IrWhile(condition, Block([.. body, .. Ending, new IrAssign(_p, Add(R(_p), by))])), Sum(Near(R(_p)))];

  private static string Ran(IrModule module, int number, double given) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, number), IrValue.Of(given)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The type of the position afterwards, the module well typed and its results those of before.</summary>
  private static string Position(params IrStmt[] body) {
    var module = Module(body);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = GoFloatCounters.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var number in _numbers)
      foreach (var given in _given)
        Assert.That(Ran(lowered, number, given), Is.EqualTo(Ran(module, number, given)), () => $"f({number}, {given})\n{module.Functions[0]}\n{lowered.Functions[0]}");
    return lowered.Functions[0].Locals.Single(local => local.Name == _p.Name).Type.ToString();
  }

  // ---- Conditions of a sum ----------------------------------------------------------------------

  private static IEnumerable<TestCaseData> Sums() {
    TestCaseData Case(string name, double first, double by, IrBinaryOp op, IrExpr left, IrExpr right, string type) => new TestCaseData(first, by, Bin(op, left, right), type).SetName($"ASum_BoundsItsPosition({name})");
    var (p, sixteen) = (R(_p), F64(16));
    yield return Case("p + 16 <= n", 0, 16, IrBinaryOp.LessOrEqual, Add(p, sixteen), Size, "i32");
    yield return Case("16 + p < n", 0, 16, IrBinaryOp.Less, Add(sixteen, p), Size, "i32");
    yield return Case("n >= p + 16", 0, 16, IrBinaryOp.GreaterOrEqual, Size, Add(p, sixteen), "i32");
    yield return Case("n > 16 + p", 0, 16, IrBinaryOp.Greater, Size, Add(sixteen, p), "i32");
    yield return Case("n - p >= 16", 0, 16, IrBinaryOp.GreaterOrEqual, Minus(Size, p), sixteen, "i32");
    yield return Case("16 < n - p", 0, 16, IrBinaryOp.Less, sixteen, Minus(Size, p), "i32");
    yield return Case("p - 5 < n", 0, 16, IrBinaryOp.Less, Minus(p, F64(5)), Size, "i32");
    yield return Case("p - 16 >= 0, down", 255, -16, IrBinaryOp.GreaterOrEqual, Minus(p, sixteen), F64(0), "i32");
    yield return Case("0 < p + n, down", 255, -16, IrBinaryOp.Less, F64(0), Add(p, Size), "i32");
    yield return Case("n - p < 9, down", 255, -16, IrBinaryOp.Less, Minus(Size, p), F64(9), "i32");
    yield return Case("p + 16 <= n / 3, a fraction", 0, 16, IrBinaryOp.LessOrEqual, Add(p, sixteen), Bin(IrBinaryOp.Divide, Size, F64(3)), "i32");
    yield return Case("the last is the largest", int.MaxValue - 40.0, 16, IrBinaryOp.LessOrEqual, Add(p, sixteen), F64(int.MaxValue), "i32");
    yield return Case("the last is one more", int.MaxValue - 40.0, 16, IrBinaryOp.LessOrEqual, Add(p, sixteen), F64(int.MaxValue + 1.0), "i64");
    yield return Case("the last is the largest, p - 16", int.MaxValue - 40.0, 16, IrBinaryOp.LessOrEqual, Minus(p, sixteen), F64(int.MaxValue - 32.0), "i32");
    yield return Case("the last is one more, p - 16", int.MaxValue - 40.0, 16, IrBinaryOp.LessOrEqual, Minus(p, sixteen), F64(int.MaxValue - 31.0), "i64");
    yield return Case("the last is the least, 16 - p", int.MinValue + 40.0, -16, IrBinaryOp.LessOrEqual, Minus(sixteen, p), F64(-(double)int.MinValue), "i32");
    yield return Case("the last is one less, 16 - p", int.MinValue + 40.0, -16, IrBinaryOp.LessOrEqual, Minus(sixteen, p), F64(1 - (double)int.MinValue), "i64");
    yield return Case("p + 16 >= 0, the wrong way", 0, 16, IrBinaryOp.GreaterOrEqual, Add(p, sixteen), F64(0), "f64");
    yield return Case("n - p <= 255, the wrong way", 0, 16, IrBinaryOp.LessOrEqual, Minus(Size, p), F64(255), "f64");
    yield return Case("p + 16 != n", 0, 16, IrBinaryOp.NotEqual, Add(p, sixteen), Size, "f64");
    yield return Case("p + x <= n, a number only given", 0, 16, IrBinaryOp.LessOrEqual, Add(p, R(_x)), Size, "f64");
    yield return Case("p + 16 <= x", 0, 16, IrBinaryOp.LessOrEqual, Add(p, sixteen), R(_x), "f64");
    yield return Case("p * 2 <= n", 0, 16, IrBinaryOp.LessOrEqual, Bin(IrBinaryOp.Multiply, p, F64(2)), Size, "f64");
    yield return Case("p + p <= n", 0, 16, IrBinaryOp.LessOrEqual, Add(p, p), Size, "i32");
  }

  [TestCaseSource(nameof(Sums))]
  public void ASum_BoundsItsPosition(double first, double by, IrExpr condition, string type)
    => Assert.That(Position(Loop(first, condition, F64(by), Sum(Near(R(_p))))), Is.EqualTo(type));

  // ---- The rate ---------------------------------------------------------------------------------

  private static readonly IrBinary _within = Bin(IrBinaryOp.LessOrEqual, Add(R(_p), Float(R(_r))), Size);

  /// <summary><c>p + r &lt;= n</c>, stepped by <c>r</c>: an integer where <c>r</c> is known not to be negative.</summary>
  private static string Rated(params IrStmt[] rate) => Position([.. rate, .. Loop(0, _within, Float(R(_r)), new IrExprStmt(R(_s)))]);

  private static IrDeclare Rate(IrExpr value) => new(_r, value);

  private static readonly IrBinary _many = Bin(IrBinaryOp.Greater, R(_n), I(16));

  [Test]
  public void ARateOfKnownValues_StepsAnInteger() => Assert.Multiple(() => {
    Assert.That(Rated(Rate(I(16))), Is.EqualTo("i32"), "one");
    Assert.That(Rated(Rate(new IrConditional(_many, I(32), I(16)))), Is.EqualTo("i32"), "a choice");
    Assert.That(Rated(Rate(null!), new IrIf(_many, Block(new IrAssign(_r, I(32))), Block(new IrAssign(_r, I(16))))), Is.EqualTo("i32"), "declared before");
    Assert.That(Rated(Rate(Bin(IrBinaryOp.And, R(_n), I(31)))), Is.EqualTo("i32"), "a mask");
    Assert.That(Rated(Rate(new IrConvert(IrType.I32, F64(24), IrConversion.Trap))), Is.EqualTo("i32"), "a number converted");
    Assert.That(Rated(Rate(I(int.MaxValue))), Is.EqualTo("i32"), "the largest");
  });

  /// <summary>A variable is followed through others, by its interval (#4367) also where it comes back to itself or is stepped.</summary>
  [Test]
  public void ARateOfOtherVariables_IsFollowed() => Assert.Multiple(() => {
    Assert.That(Rated(new IrDeclare(_q, I(16)), Rate(R(_q))), Is.EqualTo("i32"), "two");
    Assert.That(Rated(new IrDeclare(_t, I(16)), new IrDeclare(_q, R(_t)), Rate(R(_q))), Is.EqualTo("i32"), "three");
    Assert.That(Rated(new IrDeclare(_u, I(16)), new IrDeclare(_t, R(_u)), new IrDeclare(_q, R(_t)), Rate(R(_q))), Is.EqualTo("i32"), "four");
    Assert.That(Rated(new IrDeclare(_q, I(16)), Rate(R(_q)), new IrAssign(_q, R(_r))), Is.EqualTo("i32"), "a circle");
    Assert.That(Rated(Rate(I(16)), new IrExprStmt(new IrStep(R(_r), false, true, false))), Is.EqualTo("i32"), "a step");
  });

  [Test]
  public void ARateThatMayBeNegative_StepsAFloat() => Assert.Multiple(() => {
    Assert.That(Rated(Rate(R(_n))), Is.EqualTo("f64"), "a parameter");
    Assert.That(Rated(Rate(new IrConditional(_many, I(16), I(-1)))), Is.EqualTo("f64"), "one of two");
    Assert.That(Rated(Rate(I(16)), new IrIf(_many, Block(new IrAssign(_r, R(_n))), null)), Is.EqualTo("f64"), "a later one");
    Assert.That(Rated(Rate(Near(R(_x)))), Is.EqualTo("f64"), "a float converted");
    Assert.That(Rated(Rate(new IrConvert(IrType.I32, Minus(Size, F64(300)), IrConversion.Trap))), Is.EqualTo("f64"), "a whole number converted");
  });

  /// <summary>What writes a variable otherwise leaves it any value of its type.</summary>
  [Test]
  public void ARateWrittenOtherwise_StepsAFloat() => Assert.Multiple(() => {
    Assert.That(Rated(Rate(I(16)), Sum(new IrBind(_r, R(_n)))), Is.EqualTo("f64"), "a binding");
    var reference = L("ref", IrType.I32) with { Mode = IrLocalMode.Ref };
    Assert.That(Rated(Rate(I(16)), new IrDeclare(reference, new IrRef(R(_r))), new IrRefStore(reference, R(_n))), Is.EqualTo("f64"), "a reference");
    var inside = new IrBlockValue(Block(new IrAssign(_r, R(_n))), I(1));
    Assert.That(Rated(Rate(I(16)), Sum(inside)), Is.EqualTo("f64"), "a block value");
    var closure = IrLambda.Of([], IrType.I32, [], Block(new IrAssign(_r, R(_n)), new IrReturn(I(1))));
    Assert.That(Rated(Rate(I(16)), Sum(new IrInvoke(IrType.I32, closure, []))), Is.EqualTo("f64"), "a closure");
    var pointer = L("pointer", IrType.Pointer(IrType.I32));
    Assert.That(Rated(Rate(I(16)), new IrDeclare(pointer, new IrIntrinsic(IrIntrinsicOp.AddressOf, pointer.Type, [R(_r)]))), Is.EqualTo("f64"), "an address");
    // The body writes the element as well: that is not all it holds.
    var body = Block([new IrIf(_many, Block(new IrAssign(_r, I(16))), null), .. Loop(0, _within, Float(R(_r)), new IrExprStmt(R(_s)))]);
    Assert.That(Position(new IrForEachSequence(_r, new IrArraySequence(new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [I(16), R(_n)])), body)), Is.EqualTo("f64"), "an element of a sequence");
    Assert.That(Position(new IrForEachCollection(new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.I32), [I(16), R(_n)]), EnumerationMode.Live, _r, null, body)), Is.EqualTo("f64"), "an element of a list");
  });

  // ---- Checks in both arms ----------------------------------------------------------------------

  /// <summary>Stepped by any number, below a bound: what the arms check says how far the position gets.</summary>
  private static string Armed(IrStmt then, IrStmt? other) => Position(Loop(0, Bin(IrBinaryOp.LessOrEqual, Add(R(_p), Float(R(_n))), Size), Float(R(_n)), new IrIf(_many, Block(then), other is null ? null : Block(other))));

  [Test]
  public void AnIndexBothArmsCheck_BoundsThePositionBehindThem() => Assert.Multiple(() => {
    var read = Sum(Index(R(_p)));
    Assert.That(Armed(read, Block(new IrExprStmt(R(_s)), read)), Is.EqualTo("i64"), "both");
    Assert.That(Armed(read, null), Is.EqualTo("f64"), "one");
    Assert.That(Armed(read, new IrExprStmt(R(_s))), Is.EqualTo("f64"), "the first");
    Assert.That(Armed(new IrExprStmt(R(_s)), read), Is.EqualTo("f64"), "the second");
    Assert.That(Armed(read, Block(read, new IrAssign(_p, Minus(R(_p), F64(16))))), Is.EqualTo("f64"), "an arm that moves it behind its check");
  });

}
