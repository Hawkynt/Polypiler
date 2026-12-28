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
/// The whole numbers <c>GoFloatCounters</c> follows through a minimum, a rounding and a choice (#3910), below bounds that
/// are no whole numbers themselves (#3909), and behind the checks of conversions (#3908). The interpreter runs every module
/// before and after. The packages are run in <c>tests/features/lang/go/be-go-whole-bounds.feature</c>.
/// </summary>
[TestFixture]
public sealed class WholeBoundTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.F64);
  private static readonly IrLocal _m = L("m", IrType.F64);
  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));

  private static readonly int[] _numbers = [0, 1, 3, 4, 5, 16, 17, -1, -7];

  /// <summary>The number the module is only given, by what tells it from a whole one.</summary>
  private static readonly double[] _given = [6, 0, 2.5, -1, double.NaN];

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrBinary Over(IrExpr left, double right) => Bin(IrBinaryOp.Divide, left, F64(right));

  private static IrBinary Times(IrExpr left, double right) => Bin(IrBinaryOp.Multiply, left, F64(right));

  private static IrIntrinsic Op(IrIntrinsicOp op, params IrExpr[] arguments) => new(op, IrType.F64, arguments);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  /// <summary>The number given, from 0 to 31: a dividend that is never negative.</summary>
  private static IrConvert Few => Float(Bin(IrBinaryOp.And, R(_n), I(31)));

  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrConvert Near(IrExpr value) => new(IrType.I32, value, IrConversion.Saturate);

  private static IrAssign Step(IrLocal local, double by) => new(local, Add(R(local), F64(by)));

  /// <summary><c>s = s * 3 + value</c>, which tells the order and the values of the passes.</summary>
  private static IrAssign Sum(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), value));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_n, _x], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))])]);

  private static IrModule Count(IrExpr condition, params IrStmt[] body) => Count(1, condition, body);

  /// <summary>By 16 a pass nothing but the condition and the checks bounds the counter: the time does not (#3919).</summary>
  private static IrModule Count(double by, IrExpr condition, params IrStmt[] body) => Module(new IrDeclare(_i, F64(0)), new IrFor(condition, Block(body), Block(Step(_i, by))));

  private static string Ran(IrModule module, int number, double given) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, number), IrValue.Of(given)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The module afterwards, well typed and with the results of before.</summary>
  private static IrFunction Same(IrModule module) {
    var lowered = GoFloatCounters.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var number in _numbers)
      foreach (var given in _given)
        Assert.That(Ran(lowered, number, given), Is.EqualTo(Ran(module, number, given)), () => $"f({number}, {given})\n{module.Functions[0]}\n{lowered.Functions[0]}");
    return lowered.Functions[0];
  }

  private static string Of(IrModule module, IrLocal local) => Same(module).Locals.Single(other => other.Name == local.Name).Type.ToString();

  // ---- Whole numbers through a minimum, a rounding and a choice (#3910) ------------------------

  private static IEnumerable<TestCaseData> Lengths() {
    TestCaseData Case(string name, IrExpr value, string type) => new TestCaseData(value, type).SetName($"ALength_IsWhole({name})");
    var number = Float(R(_n));
    yield return Case("min", Op(IrIntrinsicOp.Min, F64(16), number), "i32");
    yield return Case("max", Op(IrIntrinsicOp.Max, number, F64(3)), "i32");
    yield return Case("a clamp", Op(IrIntrinsicOp.Min, Op(IrIntrinsicOp.Max, Add(number, F64(1)), F64(0)), F64(9)), "i32");
    yield return Case("min with a number only given", Op(IrIntrinsicOp.Min, F64(16), R(_x)), "f64");
    yield return Case("min of what may be -0", Op(IrIntrinsicOp.Min, F64(0), Times(number, -1)), "f64");
    yield return Case("max with -0", Op(IrIntrinsicOp.Max, F64(-0.0), number), "f64");
    yield return Case("a choice", new IrConditional(Bin(IrBinaryOp.Greater, number, F64(8)), F64(8), number), "i32");
    yield return Case("a choice of a number only given", new IrConditional(Bin(IrBinaryOp.Greater, number, F64(8)), R(_x), number), "f64");
    yield return Case("a choice of -0", new IrConditional(Bin(IrBinaryOp.Greater, number, F64(8)), F64(-0.0), number), "f64");
    yield return Case("half, floor", Op(IrIntrinsicOp.Floor, Over(Few, 2)), "i32");
    yield return Case("a quarter, ceiling", Op(IrIntrinsicOp.Ceiling, Over(Few, 4)), "i32");
    yield return Case("by one, ceiling", Op(IrIntrinsicOp.Ceiling, Over(Few, 1)), "i32");
    yield return Case("a third, truncated", Op(IrIntrinsicOp.Truncate, Over(Few, 3)), "i32");
    yield return Case("by the largest divisor", Op(IrIntrinsicOp.Ceiling, Over(Few, int.MaxValue)), "i32");
    yield return Case("by one more", Op(IrIntrinsicOp.Ceiling, Over(Few, 2147483648)), "f64");
    yield return Case("a number, floor", Op(IrIntrinsicOp.Floor, number), "i32");
    yield return Case("half of what may be negative", Op(IrIntrinsicOp.Floor, Over(number, 2)), "i32");
    yield return Case("an eighth of it and more", Op(IrIntrinsicOp.Floor, Over(Bin(IrBinaryOp.Subtract, number, F64(5)), 8)), "i32");
    yield return Case("a third of what may be negative", Op(IrIntrinsicOp.Floor, Over(number, 3)), "f64");
    yield return Case("half of it, truncated", Op(IrIntrinsicOp.Truncate, Over(number, 2)), "f64");
    yield return Case("half of it, ceiling", Op(IrIntrinsicOp.Ceiling, Over(number, 2)), "f64");
    yield return Case("half of what is too far below 0", Op(IrIntrinsicOp.Floor, Over(Times(Float(Bin(IrBinaryOp.And, R(_n), I(1))), -4503599627370496), 2)), "f64");
    yield return Case("half of -0", Op(IrIntrinsicOp.Floor, Over(Bin(IrBinaryOp.Subtract, F64(-0.0), F64(0)), 2)), "f64");
    yield return Case("by a fraction", Op(IrIntrinsicOp.Floor, Over(Few, 2.5)), "f64");
    yield return Case("by zero", Op(IrIntrinsicOp.Floor, Over(Few, 0)), "f64");
    yield return Case("by a negative number", Op(IrIntrinsicOp.Floor, Over(Few, -2)), "f64");
    yield return Case("by a number", Op(IrIntrinsicOp.Floor, Bin(IrBinaryOp.Divide, F64(100), Add(Few, F64(1)))), "f64");
    yield return Case("the quotient itself", Over(Few, 2), "f64");
    yield return Case("the root", Op(IrIntrinsicOp.Sqrt, Few), "f64");
    yield return Case("the largest dividend", Op(IrIntrinsicOp.Floor, Over(Bin(IrBinaryOp.Subtract, Times(Float(Bin(IrBinaryOp.And, R(_n), I(1))), 4503599627370494), F64(0)), 2)), "f64");
  }

  [TestCaseSource(nameof(Lengths))]
  public void ALength_IsWhole(IrExpr value, string type)
    => Assert.That(Of(Module(new IrDeclare(_m, value), Sum(Near(R(_m))), Sum(Near(Add(R(_m), F64(1))))), _m), Is.EqualTo(type));

  /// <summary>Where the dividend of a ceiling passes an <c>i32</c> on the way, it is computed with 64 bits.</summary>
  [Test]
  public void ACeiling_HasRoomForItsDividend() {
    var largest = Float(Bin(IrBinaryOp.And, Bin(IrBinaryOp.Or, R(_n), I(int.MaxValue)), I(int.MaxValue)));
    var function = Same(Module(new IrDeclare(_m, Op(IrIntrinsicOp.Ceiling, Over(largest, 4))), Sum(Near(R(_m)))));
    Assert.That(function.Locals.Single(local => local.Name == "m").Type, Is.EqualTo(IrType.I32));
    Assert.That(IrTree.Nodes(function.Body).OfType<IrBinary>().Single(node => node.Op == IrBinaryOp.Divide).Type, Is.EqualTo(IrType.I64));
  }

  /// <summary>What the condition says holds in the number it chooses.</summary>
  [Test]
  public void AChoice_KnowsItsCondition() {
    var below = new IrConditional(Bin(IrBinaryOp.GreaterOrEqual, R(_m), F64(1)), Op(IrIntrinsicOp.Floor, Over(R(_m), 2)), F64(0));
    var function = Same(Module(new IrDeclare(_m, Float(R(_n))), new IrDeclare(_i, below), Sum(Near(R(_i)))));
    Assert.That(function.Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.I32));
  }

  /// <summary><c>int32(min(n, 2147483647))</c>: the bounds a number of 64 bits may pass, and no others.</summary>
  [TestCase(2, 0, "Min Max")]
  [TestCase(1, 1, "Min")]
  [TestCase(1, -1, "Max")]
  [TestCase(1, 0, "")]
  public void ASaturation_IsOfTheInteger(double factor, double more, string bounds) {
    var function = Same(Module(new IrDeclare(_m, Add(Times(Float(R(_n)), factor), F64(more))), new IrIf(Bin(IrBinaryOp.Equal, R(_m), F64(3)), Block(Sum(I(1))), null), Sum(Near(R(_m)))));
    Assert.That(IrTree.Nodes(function.Body).OfType<IrIntrinsic>().Select(node => node.Op.ToString()).Order().Reverse(), Is.EqualTo(bounds.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    Assert.That(IrTree.Nodes(function.Body).OfType<IrConvert>().Where(node => node.Contract == IrConversion.Saturate), Is.Empty);
    foreach (var number in new[] { int.MaxValue, int.MinValue, 1 << 30 })
      Assert.That(Ran(GoFloatCounters.Run(Doubled()), number, 0), Is.EqualTo(Ran(Doubled(), number, 0)));

    IrModule Doubled() => Module(new IrDeclare(_m, Add(Times(Float(R(_n)), factor), F64(more))), Sum(Near(R(_m))));
  }

  // ---- Bounds that are no whole numbers themselves (#3909) -------------------------------------

  private static IEnumerable<TestCaseData> Bounds() {
    TestCaseData Case(string name, IrExpr condition, string type) => new TestCaseData(condition, type).SetName($"ACounterBelowAFraction({name})");
    var quarter = Over(Few, 4);
    yield return Case("<", Less(R(_i), quarter), "i32");
    yield return Case("<=", Bin(IrBinaryOp.LessOrEqual, R(_i), quarter), "i32");
    yield return Case("> turned", Bin(IrBinaryOp.Greater, quarter, R(_i)), "i32");
    yield return Case(">= turned", Bin(IrBinaryOp.GreaterOrEqual, quarter, R(_i)), "i32");
    yield return Case("a quotient that may be negative", Less(R(_i), Over(Float(R(_n)), 4)), "i32");
    yield return Case("the smaller of a number given", Less(R(_i), Op(IrIntrinsicOp.Min, Bin(IrBinaryOp.Subtract, R(_x), F64(1)), F64(4))), "i32");
    yield return Case("a sum", Less(R(_i), Add(quarter, F64(1))), "i32");
    yield return Case("a difference", Less(R(_i), Bin(IrBinaryOp.Subtract, F64(9), quarter)), "i32");
    yield return Case("a rounded one", Less(R(_i), Op(IrIntrinsicOp.Floor, Over(Float(R(_n)), 3))), "i32");
    yield return Case("a choice", Less(R(_i), new IrConditional(Bin(IrBinaryOp.Greater, R(_x), F64(1)), quarter, F64(2))), "i32");
    yield return Case("the larger of a number given", Bin(IrBinaryOp.LogicalAnd, Less(R(_i), Op(IrIntrinsicOp.Max, R(_x), F64(4))), Less(R(_i), R(_x))), "f64");
    yield return Case("by a fraction", Less(R(_i), Over(Few, 0.5)), "f64");
    yield return Case("by a negative number", Less(R(_i), Over(Few, -4)), "f64");
    yield return Case("a product", Less(R(_i), Times(quarter, 2)), "f64");
    yield return Case("a number only given", Less(R(_i), R(_x)), "f64");
  }

  /// <summary>A saturation lets everything through, so only the bound says what the counter is.</summary>
  [TestCaseSource(nameof(Bounds))]
  public void ACounterBelowAFraction(IrExpr condition, string type) => Assert.Multiple(() => {
    Assert.That(Of(Count(16, condition, Sum(Near(R(_i)))), _i), Is.EqualTo(type));
    Assert.That(Of(Count(condition, Sum(Near(R(_i)))), _i), Is.EqualTo(type == "f64" ? "i64" : type), "by one");
  });

  /// <summary>A variable that holds a fraction is as good as what is written to it; one written in terms of itself is not.</summary>
  [Test]
  public void AVariable_IsFollowedToItsValues() {
    IrModule Loop(params IrStmt[] first) => Module([.. first, new IrDeclare(_i, F64(0)), new IrFor(Less(R(_i), R(_m)), Block(Sum(Near(R(_i)))), Block(Step(_i, 16)))]);
    Assert.Multiple(() => {
      Assert.That(Of(Loop(new IrDeclare(_m, Over(Few, 4))), _i), Is.EqualTo("i32"));
      Assert.That(Of(Loop(new IrDeclare(_m, Over(Few, 4)), new IrIf(Less(R(_x), F64(1)), Block(new IrAssign(_m, F64(2.5))), null)), _i), Is.EqualTo("f64"), "a fraction itself");
      Assert.That(Of(Loop(new IrDeclare(_m, Over(Few, 4)), new IrAssign(_m, Over(R(_m), 2))), _i), Is.EqualTo("f64"), "of itself");
      Assert.That(Of(Loop(new IrDeclare(_m, R(_x))), _i), Is.EqualTo("f64"));
    });
  }

  /// <summary><c>for (let i = 0; i &lt; h; i++)</c> with a half in <c>h</c>, where <c>i</c> is an <c>i32</c> of the module already.</summary>
  [TestCase(IrBinaryOp.Less, false)]
  [TestCase(IrBinaryOp.Greater, true)]
  public void ANumberComparedWithAnInteger_IsOne(IrBinaryOp op, bool turned) {
    var k = L("k", IrType.I32);
    var condition = turned ? Bin(op, R(_m), Float(R(k))) : Bin(op, Float(R(k)), R(_m));
    IrModule Loop(IrExpr half) => Module(new IrDeclare(_m, half), new IrDeclare(k, I(0)), new IrFor(condition, Block(Sum(R(k))), Block(new IrAssign(k, Add(R(k), I(1))))));
    Assert.That(Of(Loop(Op(IrIntrinsicOp.Floor, Over(Few, 2))), _m), Is.EqualTo("i32"));
    Assert.That(Of(Loop(Over(Few, 2)), _m), Is.EqualTo("f64"), "a fraction");
  }

  /// <summary><c>i &lt; n / 4</c> is <c>i * 4 &lt; n</c>, whatever the operator and the side; around every multiple.</summary>
  [Test]
  public void AComparisonWithAQuotient_MultipliesTheOtherSide([Values(IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual)] IrBinaryOp op, [Values] bool turned) {
    var quotient = Over(Float(R(_n)), 4);
    var asked = turned ? Bin(op, quotient, R(_i)) : Bin(op, R(_i), quotient);
    var function = Same(Count(Less(R(_i), F64(7)), Sum(Near(R(_i))), new IrIf(asked, Block(Sum(I(1))), null)));
    Assert.That(IrTree.Nodes(function.Body).OfType<IrBinary>().Where(node => node.Op == IrBinaryOp.Divide), Is.Empty);
  }

  /// <summary>Two numbers a double may not tell apart by their quotient are left to the double.</summary>
  [TestCase(4503599627370495.0 / 31, false)]
  [TestCase(4503599627370496.0, true)]
  public void AQuotientOfLargeNumbers_StaysOne(double by, bool divides) {
    var asked = Less(R(_i), Over(Times(Few, Math.Floor(by)), 1));
    var function = Same(Count(Less(R(_i), F64(3)), Sum(Near(R(_i))), new IrIf(asked, Block(Sum(I(1))), null)));
    Assert.That(IrTree.Nodes(function.Body).OfType<IrBinary>().Any(node => node.Op == IrBinaryOp.Divide), Is.EqualTo(divides));
  }

  /// <summary>The passes of a loop below a fraction bound the position another variable is.</summary>
  [Test]
  public void APosition_IsBoundedByThePassesBelowAFraction() {
    IrModule Walk(IrExpr bound) => Module(new IrDeclare(_m, F64(0)), new IrDeclare(_i, F64(0)), new IrFor(Less(R(_i), bound), Block(Sum(Near(R(_m))), Step(_m, 16)), Block(Step(_i, 1))));
    Assert.Multiple(() => {
      Assert.That(Of(Walk(Over(Few, 4)), _m), Is.EqualTo("i32"));
      Assert.That(Of(Walk(R(_x)), _m), Is.EqualTo("f64"));
    });
  }

  // ---- Behind the checks of conversions (#3908) ------------------------------------------------

  private static readonly IrDeclare _array = new(_a, new IrNewArray(_a.Type, I(40)));

  private static IrFor Given(params IrStmt[] body) => Given(1, body);

  private static IrFor Given(double by, params IrStmt[] body) => new(Less(R(_i), R(_x)), Block(body), Block(Step(_i, by)));

  private static IEnumerable<TestCaseData> Checks() {
    TestCaseData Case(string name, string type, params IrStmt[] body) => new TestCaseData(Module(_array, new IrDeclare(_i, F64(0)), Given(type == "f64" ? 16 : 1, body)), type).SetName($"ACheck_BoundsWhatItLetsThrough({name})");
    var few = Less(R(_n), I(4));
    var once = new IrAssign(_s, Add(R(_s), I(1)));
    yield return Case("an assignment", "i64", Sum(Index(R(_i))));
    yield return Case("a store", "i64", new IrStore(R(_a), Index(R(_i)), I(7)), Sum(new IrArrayLoad(R(_a), I(2))));
    yield return Case("a read", "i64", Sum(new IrArrayLoad(R(_a), Index(R(_i)))));
    yield return Case("the condition of an if", "i64", new IrIf(Less(Index(R(_i)), I(3)), Block(once), Block(Sum(I(5)))));
    yield return Case("what decides &&", "i64", new IrIf(Bin(IrBinaryOp.LogicalAnd, Less(Index(R(_i)), I(3)), few), Block(once), null));
    yield return Case("a block", "i64", Block(Sum(Index(R(_i))), once));
    yield return Case("i + 2", "i32", Sum(Index(Add(R(_i), F64(2)))));
    yield return Case("2 + i", "i32", Sum(Index(Add(F64(2), R(_i)))));
    yield return Case("i - 1", "i64", Sum(Index(Bin(IrBinaryOp.Subtract, R(_i), F64(1)))));
    yield return Case("i + 1/2", "f64", Sum(Index(Add(R(_i), F64(0.5)))));
    yield return Case("a u8", "i32", Sum(new IrConvert(IrType.I32, new IrConvert(IrType.U8, R(_i), IrConversion.Trap))));
    yield return Case("an i64", "f64", Sum(new IrConvert(IrType.I32, new IrConvert(IrType.I64, R(_i), IrConversion.Trap))));
    yield return Case("a saturation", "f64", Sum(Near(R(_i))));
    yield return Case("the right of &&", "f64", new IrIf(Bin(IrBinaryOp.LogicalAnd, few, Less(Index(R(_i)), I(3))), Block(once), null));
    yield return Case("a choice", "f64", Sum(new IrConditional(few, Index(R(_i)), I(0))));
    yield return Case("a branch", "f64", new IrIf(few, Block(Sum(Index(R(_i)))), null));
    yield return Case("a pass that continues", "f64", new IrIf(few, Block(new IrContinue()), null), Sum(Index(R(_i))));
    yield return Case("written behind it", "f64", Sum(Index(R(_i))), new IrIf(Bin(IrBinaryOp.Greater, R(_i), F64(3)), Block(new IrAssign(_i, Add(R(_i), F64(1)))), null));
  }

  [TestCaseSource(nameof(Checks))]
  public void ACheck_BoundsWhatItLetsThrough(IrModule module, string type) => Assert.That(Of(module, _i), Is.EqualTo(type));

  /// <summary>An element read and written again is one store without a test for an append: the index is the same expression both times.</summary>
  [Test]
  public void AnElementReadAndWritten_IsOneStore() {
    var list = L("l", IrType.List(IrType.I32));
    IrExpr At() => new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(list), Index(R(_i))]);
    var (position, value) = (L("t", IrType.I32), L("u", IrType.I32));
    var store = new IrIf(Bin(IrBinaryOp.Equal, R(position), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)])),
      Block(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), R(value)]))),
      Block(new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(list), R(position), R(value)]))));
    var module = new IrModule("M", [Function("f", IrType.Void, [list, _x], new IrDeclare(_i, F64(0)), Given(new IrDeclare(position, Index(R(_i))), new IrDeclare(value, Add(At(), I(1))), store))]);
    var text = Emit(GoFloatCounters.Run(module));
    Assert.That(text, Does.Contain("i := int64(0)").And.Not.Contain("append("));
  }

  /// <summary>The position of a loop nothing bounds, checked in every pass in front of its step.</summary>
  [Test]
  public void APositionInALoopWithoutABound_IsAnInteger() {
    var end = new IrIf(Bin(IrBinaryOp.Greater, R(_s), I(900)), Block(new IrBreak()), null);
    IrModule Walk(params IrStmt[] body) => Module(new IrDeclare(_i, F64(0)), new IrWhile(C(IrType.Bool, 1), Block([.. body, end])));
    Assert.Multiple(() => {
      Assert.That(Of(Walk(Sum(Index(R(_i))), Step(_i, 1)), _i), Is.EqualTo("i64"));
      Assert.That(Of(Walk(Sum(Index(R(_i))), Step(_i, 0.5)), _i), Is.EqualTo("f64"), "by a half");
    });
  }

  /// <summary>One past the largest <c>i32</c> the check stops the loop in the pass it stopped before.</summary>
  [TestCase(int.MaxValue - 2.0)]
  [TestCase(int.MaxValue - 1.0)]
  [TestCase(int.MaxValue)]
  public void TheCheckItself_Stays(double first) {
    // Up to 2^31 - 1 for 7, one more for 8.
    var module = Module(new IrDeclare(_i, F64(first)), new IrFor(Less(R(_i), Add(R(_x), F64(int.MaxValue - 6.0))), Block(new IrAssign(_s, Add(R(_s), Bin(IrBinaryOp.And, Index(R(_i)), I(3))))), Block(Step(_i, 1))));
    var lowered = GoFloatCounters.Run(module);
    Assert.That(lowered.Functions[0].Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.I64));
    foreach (var more in new[] { 5.0, 6.0, 7.0, 8.0, double.PositiveInfinity })
      Assert.That(Ran(lowered, 0, more), Is.EqualTo(Ran(module, 0, more)), $"up to {more}");
    Assert.That(Ran(module, 0, 8), Is.Not.EqualTo(Ran(module, 0, 7)).And.Contains("verflow"));
  }

  // ---- Where nothing but time bounds a position (#3919) ----------------------------------------

  /// <summary>A loop nothing says the passes of, which ends behind the fourth.</summary>
  private static IrModule Endless(IrExpr first, params IrStmt[] body) {
    var passes = L("p", IrType.I32);
    return Module(new IrDeclare(passes, I(0)), new IrDeclare(_m, first), new IrWhile(new IrUnary(IrUnaryOp.LogicalNot, Bin(IrBinaryOp.Equal, R(passes), I(4))), Block([new IrAssign(passes, Add(R(passes), I(1))), .. body])));
  }

  private static IEnumerable<TestCaseData> Positions() {
    TestCaseData Case(string name, string type, IrExpr first, params IrStmt[] body) => new TestCaseData(Endless(first, body), type).SetName($"APositionNothingBounds({name})");
    var read = Sum(Near(R(_m)));
    IrAssign By(IrExpr by) => new(_m, Add(R(_m), by));
    yield return Case("by 1", "i64", F64(4), read, Step(_m, 1));
    yield return Case("by 15", "i64", F64(0), read, Step(_m, 15));
    yield return Case("by 16", "f64", F64(0), read, Step(_m, 16));
    yield return Case("by -15", "i64", F64(0), read, Step(_m, -15));
    yield return Case("by -16", "f64", F64(0), read, Step(_m, -16));
    yield return Case("twice by 7 and 8", "i64", F64(0), read, Step(_m, 7), read, Step(_m, 8));
    yield return Case("twice by 8", "f64", F64(0), read, Step(_m, 8), read, Step(_m, 8));
    yield return Case("up by 15 and down by 15", "i64", F64(0), read, Step(_m, 15), Step(_m, -15));
    yield return Case("by up to 15", "i64", F64(0), read, By(Float(Bin(IrBinaryOp.And, R(_n), I(15)))));
    yield return Case("by up to 31", "f64", F64(0), read, By(Few));
    yield return Case("by any number", "f64", F64(0), read, By(Float(R(_n))));
    yield return Case("by a number given", "f64", F64(0), read, By(R(_x)));
    yield return Case("by a half", "f64", F64(0), read, Step(_m, 0.5));
    yield return Case("from a number given", "f64", R(_x), read, Step(_m, 1));
    yield return Case("from a fraction", "f64", F64(2.5), read, Step(_m, 1));
    yield return Case("from -0", "f64", F64(-0.0), read, Step(_m, 1));
    yield return Case("from 2^53 less 15 * 2^49", "f64", F64(562949953421312), read, Step(_m, 15));
    yield return Case("from one below it", "i64", F64(562949953421311), read, Step(_m, 15));
    yield return Case("set again", "i64", F64(3), read, Step(_m, 1), new IrIf(Less(R(_s), I(20)), Block(new IrAssign(_m, Few)), null));
    yield return Case("nothing reads it", "f64", F64(0), Step(_m, 1), new IrIf(Less(R(_m), R(_x)), Block(Sum(I(1))), null));
    yield return Case("compared with an integer", "i64", F64(0), Step(_m, 1), new IrIf(Less(R(_m), Float(R(_n))), Block(Sum(I(1))), null));
    yield return Case("a check in every pass", "i64", F64(0), Sum(Index(R(_m))), Step(_m, 1));
    yield return Case("nested in a few passes", "i64", F64(0), Few8(read, Step(_m, 1)));
    yield return Case("nested in no pass", "i32", F64(6), Loop(0, read, Step(_m, 1)), read);
    yield return Case("nested by 16", "f64", F64(0), Few8(read, Step(_m, 16)));

    static IrBlock Few8(params IrStmt[] body) => Loop(8, body);
    static IrBlock Loop(int passes, params IrStmt[] body) {
      var k = L("k", IrType.I32);
      return Block(new IrDeclare(k, I(0)), new IrFor(Less(R(k), I(passes)), Block(body), Block(new IrAssign(k, Add(R(k), I(1))))));
    }
  }

  [TestCaseSource(nameof(Positions))]
  public void APositionNothingBounds(IrModule module, string type) => Assert.That(Of(module, _m), Is.EqualTo(type));

  /// <summary>The conditions first, then the checks: they may give an <c>i32</c>, the time never does.</summary>
  [Test]
  public void TheTime_IsTheLastResort() => Assert.Multiple(() => {
    Assert.That(Of(Count(Less(R(_i), Few), Sum(Near(R(_i)))), _i), Is.EqualTo("i32"));
    Assert.That(Of(Module(_array, new IrDeclare(_i, F64(0)), Given(Sum(Index(Add(R(_i), F64(2)))))), _i), Is.EqualTo("i32"));
    Assert.That(Of(Module(_array, new IrDeclare(_i, F64(0)), Given(Sum(Near(Add(R(_i), F64(2)))))), _i), Is.EqualTo("i64"));
  });

  // ---- At random -------------------------------------------------------------------------------

  /// <summary>Loops below bounds, with checks and lengths drawn at random, give what they gave.</summary>
  [Test]
  public void RandomBounds_GiveWhatTheyGave() {
    var random = new Random(3908);
    var passes = L("p", IrType.I32);
    IrLocal[] locals = [_i, _m];
    IrExpr Value(int depth) => random.Next(depth > 0 ? 14 : 5) switch {
      0 => F64(random.Next(-4, 9)),
      1 => R(locals[random.Next(2)]),
      2 => random.Next(3) == 0 ? R(_x) : Few,
      3 => Float(R(_n)),
      4 => F64(new[] { 0.5, -0.0, 2147483647, -2147483648, 4294967296 }[random.Next(5)]),
      5 or 6 => Op(random.Next(2) == 0 ? IrIntrinsicOp.Min : IrIntrinsicOp.Max, Value(depth - 1), Value(depth - 1)),
      7 or 8 => Op(new[] { IrIntrinsicOp.Floor, IrIntrinsicOp.Ceiling, IrIntrinsicOp.Truncate }[random.Next(3)], Over(Value(depth - 1), random.Next(-1, 6))),
      9 => new IrConditional(Asked(depth - 1), Value(depth - 1), Value(depth - 1)),
      10 => Over(Value(depth - 1), random.Next(1, 6)),
      var op => Bin(op == 11 ? IrBinaryOp.Add : op == 12 ? IrBinaryOp.Subtract : IrBinaryOp.Multiply, Value(depth - 1), Value(depth - 1))
    };
    IrBinary Asked(int depth) => Bin((IrBinaryOp)random.Next((int)IrBinaryOp.Equal, (int)IrBinaryOp.GreaterOrEqual + 1), Value(depth), Value(depth));
    IrExpr Read() => random.Next(5) == 0 ? Near(Value(1)) : Index(random.Next(2) == 0 ? R(locals[random.Next(2)]) : Add(R(locals[random.Next(2)]), F64(random.Next(-2, 3))));
    // The bits of a value, so that -0 is told from 0.
    IrStmt Seen(IrExpr value) => Sum(new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [value])));
    IrStmt Statement() => random.Next(7) switch {
      0 => Sum(Read()),
      1 => new IrIf(Less(Read(), I(random.Next(9))), Block(Sum(Read())), random.Next(2) == 0 ? Block(Seen(Value(1))) : null),
      2 => new IrAssign(_m, Value(2)),
      3 => Step(_m, random.Next(-2, 5)),
      4 => new IrIf(Asked(1), Block(random.Next(3) == 0 ? new IrContinue() : Sum(Read())), null),
      5 => Seen(Value(1)),
      _ => Block(Sum(Read()), Step(_m, 1))
    };

    var changed = 0;
    for (var round = 0; round < 400; ++round) {
      var step = Step(_i, random.Next(1, 4));
      var condition = Bin(random.Next(2) == 0 ? IrBinaryOp.Less : IrBinaryOp.LessOrEqual, R(_i), Value(2));
      IrStmt[] body = [new IrAssign(passes, Add(R(passes), I(1))), new IrIf(Bin(IrBinaryOp.Greater, R(passes), I(40)), Block(new IrReturn(R(_s))), null), Statement(), Statement(), Statement()];
      var module = Module(new IrDeclare(passes, I(0)), new IrDeclare(_i, F64(random.Next(-2, 4))), new IrDeclare(_m, F64(random.Next(-2, 4))), new IrAssign(_m, Value(2)), new IrFor(condition, Block(body), Block(step)), Seen(R(_i)), Seen(R(_m)));
      var lowered = GoFloatCounters.Run(module);
      if (ReferenceEquals(lowered, module))
        continue;

      ++changed;
      Assert.That(IrVerifier.Verify(lowered), Is.Empty);
      foreach (var number in new[] { -3, 0, 5, 30, int.MaxValue, int.MinValue })
        foreach (var given in _given)
          Assert.That(Ran(lowered, number, given), Is.EqualTo(Ran(module, number, given)), () => $"round {round}, f({number}, {given})\n{module.Functions[0]}\n{lowered.Functions[0]}");
    }

    Assert.That(changed, Is.GreaterThan(100));
  }

}
