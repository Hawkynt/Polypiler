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
/// The intervals <c>GoFloatCounters</c> knows of variables that are integers from the start (#4367): numbers computed
/// from a counter on <c>i32</c> are as good as those from one on <c>f64</c>. Integers wrap around, so what a condition
/// says of one ends where a step may leave its type. The interpreter runs every module before and after.
/// </summary>
[TestFixture]
public sealed class WholeIntegerTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _j = L("j", IrType.I32);
  private static readonly IrLocal _f = L("i", IrType.F64);

  private static readonly int[] _numbers = [0, 1, 3, 7, -1, -5, int.MaxValue, int.MinValue];

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  /// <summary>The nearest <c>i32</c> of a number, as <c>slice</c> takes its bounds.</summary>
  private static IrConvert Near(IrExpr value) => new(IrType.I32, value, IrConversion.Saturate);

  private static IrExpr Pages(IrExpr number) => Near(Bin(IrBinaryOp.Multiply, number, F64(65536)));

  private static IrAssign Step(IrLocal local, long by) => new(local, Add(R(local), C(local.Type, by)));

  /// <summary><c>s = s * 3 + value</c>, which tells the order and the values of the passes.</summary>
  private static IrAssign Sum(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), value));

  /// <summary><c>s = s * 3 + (value &lt; 0 ? 1 : 2)</c>: the comparison is gone where the value is known not to be negative.</summary>
  private static IrAssign Sign(IrExpr value) => Sum(new IrConditional(Bin(IrBinaryOp.Less, value, F64(0)), I(1), I(2)));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_n], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))])]);

  /// <summary>A bound of at most seven, which may be negative.</summary>
  private static IrBinary Few => Bin(IrBinaryOp.Remainder, R(_n), I(8));

  /// <summary>A bound of at most seven the pass does not know, which any <c>i32</c> may be.</summary>
  private static IrIntrinsic Open => new(IrIntrinsicOp.Min, IrType.I32, [R(_n), I(7)]);

  private static IrModule Count(long start, long by, IrExpr condition, params IrStmt[] body)
    => Module(new IrDeclare(_i, I(start)), new IrFor(condition, Block(body), Block(Step(_i, by))));

  private static string Ran(IrModule module, int number) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, number)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The module afterwards, well typed and with the results of before.</summary>
  private static IrFunction Same(IrModule module) {
    var lowered = GoFloatCounters.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var number in _numbers)
      Assert.That(Ran(lowered, number), Is.EqualTo(Ran(module, number)), () => $"f({number})\n{module.Functions[0]}\n{lowered.Functions[0]}");
    Assert.That(lowered.Functions[0].Locals.Where(local => local.Type.IsInteger), Is.SupersetOf(module.Functions[0].Locals.Where(local => local.Type.IsInteger)), "no integer is retyped");
    return lowered.Functions[0];
  }

  private static List<IrExpr> Nodes(IrFunction function) => [.. IrTree.Nodes(function.Body)];

  private static bool HasFloats(IrFunction function) => Nodes(function).Any(node => node.Type.Kind == IrTypeKind.F64);

  /// <summary>Whether a choice is left that is not decided.</summary>
  private static bool Asks(IrFunction function) => Nodes(function).OfType<IrConditional>().Any(choice => choice.Condition is not IrConst);

  private static bool Clamps(IrFunction function, IrIntrinsicOp op) => Nodes(function).OfType<IrIntrinsic>().Any(node => node.Op == op);

  // ---- The scenario of the issue ---------------------------------------------------------------

  [Test]
  public void APageOfACounter_IsComputedWithIntegers() {
    var function = Same(Count(0, 1, Less(R(_i), Open), Sum(Pages(Float(R(_i))))));
    Assert.That(HasFloats(function), Is.False);
    Assert.That(Clamps(function, IrIntrinsicOp.Min), Is.True, "2^31 * 65536 is no i32");
    Assert.That(Clamps(function, IrIntrinsicOp.Max), Is.False, "the counter starts at 0");
  }

  [Test]
  public void TheSameCounter_OnF64_GivesTheSameBody() {
    IrStmt[] floats = [new IrDeclare(_f, F64(0)), new IrFor(Less(R(_f), Float(Open)), Block(Sum(Pages(R(_f)))), Block(new IrAssign(_f, Add(R(_f), F64(1)))))];
    var integer = Same(Count(0, 1, Less(R(_i), Open), Sum(Pages(Float(R(_i))))));
    var before = Nodes(GoFloatCounters.Run(Module(floats)).Functions[0]).Where(node => node is IrIntrinsic or IrConvert).Select(node => node.ToString());
    Assert.That(Nodes(integer).Where(node => node is IrIntrinsic or IrConvert).Select(node => node.ToString()), Is.EqualTo(before));
  }

  // ---- What a counter starts from, steps by and ends at ----------------------------------------

  private static IEnumerable<TestCaseData> Known() {
    TestCaseData Case(string name, bool asks, IrModule module) => new TestCaseData(module, asks).SetName($"ACounter_IsKnownNotToBeNegative({name})");
    var number = Float(R(_i));
    yield return Case("from 0", false, Count(0, 1, Less(R(_i), Few), Sign(number)));
    yield return Case("from -1", true, Count(-1, 1, Less(R(_i), Few), Sign(number)));
    yield return Case("the bound on the left", false, Count(0, 1, Bin(IrBinaryOp.Greater, Few, R(_i)), Sign(number)));
    yield return Case("up to its bound", true, Count(0, 1, Bin(IrBinaryOp.LessOrEqual, R(_i), Bin(IrBinaryOp.Or, R(_n), I(0))), Sign(number), new IrIf(Bin(IrBinaryOp.Greater, R(_i), I(3)), Block(new IrBreak()), null)));
    yield return Case("up to a bound of its own", false, Count(0, 1, Bin(IrBinaryOp.LessOrEqual, R(_i), Few), Sign(number)));
    yield return Case("a bound that is a float", false, Count(0, 1, Less(number, Float(Few)), Sign(number)));
    yield return Case("no bound", true, Count(0, 1, Bin(IrBinaryOp.NotEqual, R(_i), Bin(IrBinaryOp.And, R(_n), I(7))), Sign(number)));
    yield return Case("down to 0", false, Count(9, -1, Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(0)), Sign(number)));
    yield return Case("down without end", true, Count(9, -1, Bin(IrBinaryOp.NotEqual, R(_i), I(-3)), Sign(number)));
    yield return Case("a remainder", false, Module(new IrDeclare(_j, I(0)), new IrDeclare(_i, I(0)), new IrFor(Less(R(_j), Few), Block(Sign(number), new IrAssign(_i, Bin(IrBinaryOp.Remainder, Add(R(_i), I(5)), I(72)))), Block(Step(_j, 1)))));
    yield return Case("a position", false, Module(new IrDeclare(_j, I(0)), new IrDeclare(_i, I(0)), new IrFor(Less(R(_j), Bin(IrBinaryOp.And, R(_n), I(7))), Block(Sign(number), Step(_i, 4)), Block(Step(_j, 1)))));
    yield return Case("a position that may wrap", true, Module(new IrDeclare(_j, I(0)), new IrDeclare(_i, I(0)), new IrFor(Less(R(_j), Bin(IrBinaryOp.And, R(_n), I(7))), Block(Sign(number), Step(_i, 1 << 30)), Block(Step(_j, 1)))));
    yield return Case("a step of a statement", false, Module(new IrDeclare(_i, I(0)), new IrWhile(Less(R(_i), Few), Block(Sign(number), new IrExprStmt(new IrStep(R(_i), true, true, false))))));
    yield return Case("a step in an expression", false, Module(new IrDeclare(_i, I(0)), new IrWhile(Less(R(_i), Few), Block(Sum(new IrStep(R(_i), true, true, false)), Sign(number)))));
    yield return Case("nothing written first", false, Module(new IrDeclare(_i, null), new IrFor(Less(R(_i), Few), Block(Sign(number)), Block(Step(_i, 1)))));
    yield return Case("an unknown value", true, Module(new IrDeclare(_i, R(_n)), Sign(number)));
    yield return Case("a value converted", false, Module(new IrDeclare(_i, new IrConvert(IrType.I32, new IrConvert(IrType.U8, R(_n)))), Sign(number)));
    yield return Case("a value cut off", true, Module(new IrDeclare(L("i", IrType.I8), new IrConvert(IrType.I8, Bin(IrBinaryOp.And, R(_n), I(255)))), Sign(Float(R(L("i", IrType.I8))))));
    yield return Case("a value bound", false, Module(new IrDeclare(_i, I(1)), new IrAssign(_i, I(2)), Sum(new IrBind(_i, Bin(IrBinaryOp.And, R(_n), I(7)))), Sign(number)));
  }

  [TestCaseSource(nameof(Known))]
  public void ACounter_IsKnownNotToBeNegative(IrModule module, bool asks) => Assert.That(Asks(Same(module)), Is.EqualTo(asks));

  /// <summary>A variable written only where a condition never holds has no number, and is any for what is behind.</summary>
  [Test]
  public void AVariableNothingReachableWrites_IsNotKnown() {
    var never = new IrIf(Less(R(_i), I(0)), Block(new IrDeclare(_j, R(_i)), Sum(Pages(Float(R(_j)))), new IrExprStmt(new IrStep(R(_j), true, true, false)), Sign(Float(R(_j)))), null);
    Assert.That(Asks(Same(Module(new IrDeclare(_i, Bin(IrBinaryOp.And, R(_n), I(7))), never, Sum(Pages(Float(R(_i))))))), Is.True);
  }

  /// <summary>A sum that needs 64 bits is left to O0030, which has more to say of it; a remainder of one is not.</summary>
  [Test]
  public void ACheckedSumOf64Bits_IsLeft() {
    IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);
    var pages = Bin(IrBinaryOp.Multiply, Float(R(_i)), F64(65536));
    Assert.That(HasFloats(Same(Count(0, 1, Less(R(_i), Open), Sum(Index(pages))))), Is.True);
    Assert.That(HasFloats(Same(Count(0, 1, Less(R(_i), Open), Sum(Index(Bin(IrBinaryOp.Remainder, pages, F64(1000))))))), Is.False);
    Assert.That(HasFloats(Same(Count(0, 1, Less(R(_i), Few), Sum(Index(pages))))), Is.False, "in 32 bits it is not");
  }

  // ---- Integers wrap around --------------------------------------------------------------------

  private static IEnumerable<TestCaseData> Wrapping() {
    TestCaseData Case(string name, bool asks, params IrStmt[] body) => new TestCaseData(Module(body), asks).SetName($"AStepThatMayWrap_EndsWhatIsKnown({name})");
    var (number, big) = (Float(R(_i)), I(int.MaxValue));
    // Three passes at most, so that the interpreter gets to the end.
    IrStmt Stop() => new IrIf(Bin(IrBinaryOp.Greater, new IrStep(R(_j), true, true, false), I(3)), Block(new IrBreak()), null);
    IrStmt[] Loop(long start, long by, IrExpr condition) => [new IrDeclare(_j, I(0)), new IrDeclare(_i, I(start)), new IrFor(condition, Block(Sign(number), Stop()), Block(Step(_i, by)))];
    yield return Case("from 2^31 - 1", true, Loop(int.MaxValue, 1, Bin(IrBinaryOp.LessOrEqual, R(_i), big)));
    yield return Case("from 2^31 - 2 below 2^31 - 1", false, Loop(int.MaxValue - 1, 1, Less(R(_i), big)));
    yield return Case("by 2 below 2^31 - 1", true, Loop(int.MaxValue - 1, 2, Less(R(_i), big)));
    yield return Case("by 2 below 2^31 - 2", false, Loop(int.MaxValue - 3, 2, Less(R(_i), I(int.MaxValue - 1))));
    // i > 5 says nothing behind a step up that wraps: only a counter with a known end is above 6 there.
    yield return Case("a step up behind a lower bound", true, new IrDeclare(_i, R(_n)), new IrIf(Bin(IrBinaryOp.Greater, R(_i), I(5)), Block(Step(_i, 1), Sign(number)), null));
    yield return Case("a step inside behind a lower bound", true, new IrDeclare(_i, R(_n)), new IrIf(Bin(IrBinaryOp.Greater, R(_i), I(5)), Block(Sum(new IrStep(R(_i), true, false, false)), Sign(number)), null));
  }

  [TestCaseSource(nameof(Wrapping))]
  public void AStepThatMayWrap_EndsWhatIsKnown(IrModule module, bool asks) => Assert.That(Asks(Same(module)), Is.EqualTo(asks));

  /// <summary>A position that is known, for it is a remainder, stepped behind a condition on it: down past an upper bound, up past a lower one.</summary>
  [TestCase(IrBinaryOp.LessOrEqual, 1, false, TestName = "AGuard_MovesWithAStep(up below)")]
  [TestCase(IrBinaryOp.LessOrEqual, -1, false, TestName = "AGuard_MovesWithAStep(down below)")]
  [TestCase(IrBinaryOp.GreaterOrEqual, 1, false, TestName = "AGuard_MovesWithAStep(up above)")]
  [TestCase(IrBinaryOp.GreaterOrEqual, -1, false, TestName = "AGuard_MovesWithAStep(down above)")]
  [TestCase(IrBinaryOp.LessOrEqual, 1, true, TestName = "AGuard_MovesWithAStep(up below, inside)")]
  [TestCase(IrBinaryOp.LessOrEqual, -1, true, TestName = "AGuard_MovesWithAStep(down below, inside)")]
  [TestCase(IrBinaryOp.GreaterOrEqual, 1, true, TestName = "AGuard_MovesWithAStep(up above, inside)")]
  [TestCase(IrBinaryOp.GreaterOrEqual, -1, true, TestName = "AGuard_MovesWithAStep(down above, inside)")]
  public void AGuard_MovesWithAStep(IrBinaryOp op, int by, bool inside) {
    IrStmt step = inside ? Sum(new IrStep(R(_i), by > 0, false, false)) : Step(_i, by);
    foreach (var bound in new[] { -2, -1, 0, 1, 2 })
      Same(Module(new IrDeclare(_i, Few), new IrIf(Bin(op, R(_i), I(bound)), Block(step, Sign(Float(R(_i))), Sum(Pages(Float(R(_i))))), null)));
  }

  // ---- What stays as it is ---------------------------------------------------------------------

  [Test]
  public void AFunctionOfIntegersAlone_StaysAsItIs() {
    var module = Count(0, 1, Less(R(_i), Few), Sum(R(_i)), new IrIf(Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(0)), Block(Sum(I(1))), null));
    Assert.That(GoFloatCounters.Run(module), Is.SameAs(module));
  }

  [Test]
  public void ACounterAClosureSees_IsNotKnown() {
    var closure = new IrLambda(IrType.Function(IrType.I32), [], [_i], [], Block(new IrReturn(R(_i))));
    var held = L("g", closure.Type);
    var function = GoFloatCounters.Run(Count(0, 1, Less(R(_i), Few), new IrDeclare(held, closure), Sign(Float(R(_i))))).Functions[0];
    Assert.That(Asks(function), Is.True);
  }

  [Test]
  public void AnUnsignedCounter_GoesPastTheSignedNumbers() {
    var counter = L("i", IrType.U32);
    var bound = Bin(IrBinaryOp.And, new IrConvert(IrType.U32, R(_n)), C(IrType.U32, 7));
    var up = Same(Module(new IrDeclare(counter, C(IrType.U32, 0)), new IrFor(Less(R(counter), bound), Block(Sum(Pages(Float(R(counter))))), Block(Step(counter, 1)))));
    Assert.That(HasFloats(up), Is.False);
    // Down from 0 is 2^32 - 1.
    Same(Module(new IrDeclare(counter, bound), new IrFor(Bin(IrBinaryOp.NotEqual, R(counter), C(IrType.U32, uint.MaxValue)), Block(Sum(Pages(Float(R(counter))))), Block(new IrAssign(counter, Bin(IrBinaryOp.Subtract, R(counter), C(IrType.U32, 1)))))));
  }

  // ---- Drawn loops -----------------------------------------------------------------------------

  /// <summary>Counters near the ends of their type, stepped and tested at random, computed on as floats.</summary>
  [Test]
  public void DrawnLoops_GiveTheSameNumbers([Range(0, 11)] int seed) {
    var random = new Random(seed);
    int[] ends = [0, 1, -1, 5, int.MaxValue, int.MaxValue - 1, int.MinValue, int.MinValue + 1, 1 << 30];
    IrBinaryOp[] tests = [IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual, IrBinaryOp.NotEqual];
    T Any<T>(T[] of) => of[random.Next(of.Length)];
    IrExpr Bound() => random.Next(4) == 0 ? R(_n) : I(Any(ends));
    IrExpr Test() => random.Next(3) == 0 ? Bin(Any(tests), Float(R(_i)), Float(Bound())) : Bin(Any(tests), R(_i), Bound());
    IrStmt Move() => random.Next(3) switch {
      0 => Step(_i, Any([1, 2, -1, 1 << 30])),
      1 => Sum(new IrStep(R(_i), random.Next(2) == 0, random.Next(2) == 0, false)),
      _ => new IrAssign(_i, Bin(Any([IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.Remainder]), R(_i), I(Any([1, 3, 72]))))
    };
    IrStmt Use() => random.Next(3) switch {
      0 => Sign(Add(Float(R(_i)), F64(Any([0.0, 1, -1])))),
      1 => Sum(Pages(Float(R(_i)))),
      _ => Sum(new IrConditional(Test(), Near(Bin(IrBinaryOp.Multiply, Float(R(_i)), F64(3))), I(7)))
    };
    for (var drawn = 0; drawn < 60; ++drawn)
      Same(Module(new IrDeclare(_j, I(0)), new IrDeclare(_i, Bound()), new IrFor(Bin(IrBinaryOp.LogicalAnd, Less(R(_j), I(5)), Test()),
        Block(Use(), new IrIf(Test(), Block(Use(), Move(), Use()), null), Use()), Block(Step(_j, 1), Move()))));
  }

}
