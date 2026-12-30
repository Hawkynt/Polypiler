using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The counters of loops that are <c>f64</c> in the IR and integers in C++ (#3883). Every loop is run by the interpreter
/// before and after. The C++ is compiled and run in <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWholeCounterTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.F64);
  private static readonly IrLocal _j = L("j", IrType.F64);
  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  /// <summary>An index as JavaScript's is converted: a number the type does not hold traps.</summary>
  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrAssign Step(IrLocal local, double by) => new(local, Add(R(local), F64(by)));

  /// <summary><c>s = s * 3 + i</c>, which tells the order and the values of the passes.</summary>
  private static IrAssign Sum(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), Index(value)));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_n, _x], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))])]);

  private static IrFor For(IrExpr condition, IrStmt step, params IrStmt[] body) => new(condition, Block(body), Block(step));

  private static IrFunction Lowered(IrModule module) => CppWholeNumbers.Run(module).Functions[0];

  /// <summary>What <c>f</c> gives for a number and 6.0: its result, or the trap that ends it.</summary>
  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument), IrValue.Of(6.0)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The type the variable named <c>i</c> has afterwards, the module well typed and its results those of before.</summary>
  private static IrType Counter(IrModule module, params int[] arguments) {
    var lowered = CppWholeNumbers.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var argument in arguments.Length > 0 ? arguments : [0, 1, 2, 7])
      Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");

    return lowered.Functions[0].Locals.Single(local => local.Name == "i").Type;
  }

  private static IrType Counter(IrExpr first, IrExpr condition, IrStmt step, params IrStmt[] body)
    => Counter(Module(new IrDeclare(_i, first), For(condition, step, body)));

  [Test]
  public void ACounterBelowABound_IsAnInteger() => Assert.Multiple(() => {
    Assert.That(Counter(F64(0), Less(R(_i), F64(12)), Step(_i, 1), Sum(R(_i))), Is.EqualTo(IrType.I32), "a constant");
    Assert.That(Counter(F64(0), Less(R(_i), F64(12)), Step(_i, 5), Sum(R(_i))), Is.EqualTo(IrType.I32), "by five");
    Assert.That(Counter(F64(1), Less(R(_i), F64(100)), new IrAssign(_i, Bin(IrBinaryOp.Multiply, R(_i), F64(2))), Sum(R(_i))), Is.EqualTo(IrType.I32), "doubled");
    Assert.That(Counter(Module(new IrDeclare(_i, null), new IrWhile(Less(R(_i), Float(R(_n))), Block(Sum(R(_i)), Step(_i, 1))))), Is.EqualTo(IrType.I32), "a while");
    Assert.That(Counter(F64(0), Less(R(_i), Float(R(_n))), new IrExprStmt(new IrStep(R(_i), true, true, false)), Sum(R(_i))), Is.EqualTo(IrType.I32), "i++");
    Assert.That(Counter(F64(9), Bin(IrBinaryOp.GreaterOrEqual, R(_i), F64(0)), new IrExprStmt(new IrStep(R(_i), false, true, false)), Sum(R(_i))), Is.EqualTo(IrType.I32), "i--");
  });

  private static IrIntrinsic Cut(IrIntrinsicOp op, IrExpr left, IrExpr right) => new(op, IrType.F64, [Bin(IrBinaryOp.Divide, left, right)]);

  /// <summary><c>const y = Math.floor(i / 5)</c> (#4506): of a number from 0 on by one from 1 on.</summary>
  [Test]
  public void AQuotientCutToAWholeNumber_IsAnInteger() => Assert.Multiple(() => {
    IrType Of(IrExpr value) => Counter(Module(new IrDeclare(_i, value), Sum(R(_i))), 0, 1, 7, 8, 1023, int.MaxValue, -1, int.MinValue);
    var small = Bin(IrBinaryOp.And, R(_n), I(1023));
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, Float(small), F64(5))), Is.EqualTo(IrType.I32));
    Assert.That(Of(Cut(IrIntrinsicOp.Truncate, Float(small), F64(5))), Is.EqualTo(IrType.I32), "cut");
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, F64(4000), Float(new IrBinary(IrBinaryOp.Add, Bin(IrBinaryOp.And, R(_n), I(7)), I(1))))), Is.EqualTo(IrType.F64), "a sum of integers may be any number");
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, F64(4000), Add(Float(Bin(IrBinaryOp.And, R(_n), I(7))), F64(1)))), Is.EqualTo(IrType.I32), "by a number from 1 to 8");
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, Float(new IrConvert(IrType.U32, R(_n))), F64(5))), Is.EqualTo(IrType.I32), "of 32 bits without a sign");
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, Float(small), Float(Bin(IrBinaryOp.And, R(_n), I(7))))), Is.EqualTo(IrType.F64), "by a number that may be 0");
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, Float(R(_n)), F64(5))), Is.EqualTo(IrType.F64), "of a number that may be below 0");
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, R(_x), F64(5))), Is.EqualTo(IrType.F64), "of a double");
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, Float(small), R(_x))), Is.EqualTo(IrType.F64), "by a double");
    Assert.That(Counter(Float(small), Bin(IrBinaryOp.Greater, R(_i), F64(0)), new IrAssign(_i, Cut(IrIntrinsicOp.Floor, R(_i), F64(2))), Sum(R(_i))), Is.EqualTo(IrType.I32), "halved in a loop");
    Assert.That(Counter(Module(new IrDeclare(_j, F64(1)), new IrDeclare(_i, F64(0)), For(Less(R(_j), F64(9)), Step(_j, 1), new IrAssign(_i, Cut(IrIntrinsicOp.Floor, F64(100), R(_j))), Sum(R(_i))))), Is.EqualTo(IrType.I32), "by a counter");
  });

  /// <summary>Below an i32 a step of one ends at 2^31 - 1 at most, a step of two may pass it.</summary>
  [Test]
  public void TheLastValue_GivesTheType() => Assert.Multiple(() => {
    Assert.That(Counter(F64(0), Less(R(_i), Float(R(_n))), Step(_i, 1), Sum(R(_i))), Is.EqualTo(IrType.I32));
    Assert.That(Counter(F64(0), Bin(IrBinaryOp.LessOrEqual, R(_i), Float(R(_n))), Step(_i, 1), Sum(R(_i))), Is.EqualTo(IrType.I64));
    Assert.That(Counter(F64(0), Less(R(_i), Float(R(_n))), Step(_i, 2), Sum(R(_i))), Is.EqualTo(IrType.I64));
    Assert.That(Counter(F64(0), Less(R(_i), Float(new IrConvert(IrType.U32, R(_n)))), Step(_i, 1), Sum(R(_i))), Is.EqualTo(IrType.I64), "below a u32");
    Assert.That(Counter(F64(0), Less(R(_i), Float(I(9))), Step(_i, 1), Sum(R(_i))), Is.EqualTo(IrType.I32), "an i32 constant");
    Assert.That(Counter(F64(int.MaxValue - 3.0), Bin(IrBinaryOp.LessOrEqual, R(_i), Float(R(_n))), Step(_i, 2), Sum(R(_i))), Is.EqualTo(IrType.I64));
    Assert.That(Counter(Module(new IrDeclare(_i, F64(int.MaxValue - 3.0)), For(Bin(IrBinaryOp.LessOrEqual, R(_i), Float(R(_n))), Step(_i, 2), Sum(R(_i)))), int.MaxValue), Is.EqualTo(IrType.I64), "past the largest");
    foreach (var length in new IrExpr[] { new IrArrayLength(new IrNewArray(_a.Type, Bin(IrBinaryOp.And, R(_n), I(7)))), new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrStrConst("abc")]) })
      Assert.That(Counter(Bin(IrBinaryOp.Subtract, Float(length), F64(1)), Bin(IrBinaryOp.GreaterOrEqual, R(_i), F64(0)), Step(_i, -1), Sum(R(_i))), Is.EqualTo(IrType.I32), "a length less one");
    // From the least i32 less one.
    Assert.That(Counter(Bin(IrBinaryOp.Subtract, Float(R(_n)), F64(1)), Bin(IrBinaryOp.GreaterOrEqual, R(_i), F64(0)), Step(_i, -1), Sum(R(_i))), Is.EqualTo(IrType.I64));
  });

  [TestCase(IrBinaryOp.Less, 0, 1, true)]
  [TestCase(IrBinaryOp.LessOrEqual, 0, 1, true)]
  [TestCase(IrBinaryOp.Greater, 9, -1, true)]
  [TestCase(IrBinaryOp.GreaterOrEqual, 9, -1, true)]
  [TestCase(IrBinaryOp.NotEqual, 0, 1, false)]
  public void EitherSideOfAComparison_Bounds(IrBinaryOp op, double first, double by, bool integer) => Assert.Multiple(() => {
    var turned = op switch { IrBinaryOp.Less => IrBinaryOp.Greater, IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual, IrBinaryOp.Greater => IrBinaryOp.Less, IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual, _ => op };
    var type = integer ? IrType.I32 : IrType.F64;
    Assert.That(Counter(F64(first), Bin(op, R(_i), F64(4)), Step(_i, by), Sum(R(_i))), Is.EqualTo(type));
    Assert.That(Counter(F64(first), Bin(turned, F64(4), R(_i)), Step(_i, by), Sum(R(_i))), Is.EqualTo(type));
    Assert.That(Counter(F64(first), Bin(IrBinaryOp.LogicalAnd, Less(R(_s), I(9)), Bin(op, R(_i), F64(4))), Step(_i, by), Sum(R(_i))), Is.EqualTo(type));
  });

  [Test]
  public void AConditionThatNeedNotHold_BoundsNothing()
    => Assert.That(Counter(F64(0), Bin(IrBinaryOp.LogicalOr, Less(R(_i), F64(4)), Less(R(_s), I(9))), Step(_i, 1), Sum(R(_i))), Is.EqualTo(IrType.F64));

  /// <summary>An array is read behind <c>&amp;&amp;</c> where the first part holds.</summary>
  [Test]
  public void TheRightOfAnd_KnowsTheLeft() {
    var array = new IrDeclare(_a, new IrNewArray(_a.Type, I(5)));
    var condition = Bin(IrBinaryOp.LogicalAnd, Less(R(_i), Float(new IrArrayLength(R(_a)))), Bin(IrBinaryOp.Equal, new IrArrayLoad(R(_a), Index(R(_i))), I(0)));
    var module = Module(array, new IrDeclare(_i, F64(0)), For(condition, Step(_i, 2), Sum(R(_i))));
    Assert.That(Counter(module), Is.EqualTo(IrType.I64));
    var read = IrTree.Nodes(Lowered(module).Body).OfType<IrArrayLoad>().Single().Index;
    Assert.That(read, Is.EqualTo(new IrConvert(IrType.I32, R(L("i", IrType.I64)))), "the index itself, not a check");
  }

  [Test]
  public void ACounterOfAnotherCounter_IsAnIntegerToo() {
    var inner = Block(new IrDeclare(_j, Add(R(_i), F64(1))), For(Less(R(_j), F64(9)), new IrAssign(_j, Add(R(_j), R(_i))), Sum(R(_j))));
    var module = Module(new IrDeclare(_i, F64(1)), For(Less(R(_i), F64(5)), Step(_i, 1), inner));
    Assert.That(Counter(module), Is.EqualTo(IrType.I32));
    Assert.That(Lowered(module).Locals.Single(local => local.Name == "j").Type, Is.EqualTo(IrType.I32));
  }

  /// <summary>What a counter is compared with or starts from is an integer as well: converted once, not in every pass.</summary>
  [Test]
  public void TheVariablesOfACounter_AreIntegersToo() {
    var bound = Module(new IrDeclare(_j, Bin(IrBinaryOp.Multiply, Float(R(_n)), F64(2))), new IrDeclare(_i, F64(0)), For(Less(R(_i), R(_j)), Step(_i, 1), Sum(R(_i))));
    var start = Module(new IrDeclare(_j, Float(R(_n))), new IrDeclare(_i, R(_j)), For(Less(R(_i), F64(9)), Step(_i, 1), Sum(R(_i))));
    Assert.Multiple(() => {
      Assert.That(Counter(bound), Is.EqualTo(IrType.I64));
      Assert.That(Lowered(bound).Locals.Single(local => local.Name == "j").Type, Is.EqualTo(IrType.I64));
      Assert.That(Counter(start), Is.EqualTo(IrType.I32));
      Assert.That(Lowered(start).Locals.Single(local => local.Name == "j").Type, Is.EqualTo(IrType.I32));
    });
  }

  /// <summary>Trees of an <c>i64</c> counter, which <see cref="IrIntegralFloats"/> has no interval for.</summary>
  [Test]
  public void WhatIsComputedFromAnI64_IsConvertedFromAnInteger() {
    // The counter passes 2^31 for the last argument.
    IrExpr Converted(IrExpr value) {
      var module = Module(new IrDeclare(_i, F64(0)), For(Less(R(_i), Bin(IrBinaryOp.Multiply, Float(R(_n)), F64(8))), Step(_i, 2147483648), new IrAssign(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), value))));
      Assert.That(Counter(module, 0, 1, 1 << 30), Is.EqualTo(IrType.I64));
      return ((IrBinary)Lowered(module).Body.Statements.OfType<IrFor>().Single().Body.Statements.OfType<IrAssign>().Single().Value).Right;
    }

    var next = Add(R(_i), F64(1));
    Assert.Multiple(() => {
      Assert.That(Converted(Index(next)), Is.InstanceOf<IrConvert>().With.Property("Contract").EqualTo(IrConversion.Trap).And.Property("Operand").Property("Type").EqualTo(IrType.I64));
      Assert.That(Converted(new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [next])), Is.InstanceOf<IrConvert>().With.Property("Contract").EqualTo(IrConversion.Wrap).And.Property("Operand").Property("Type").EqualTo(IrType.I64));
      Assert.That(Converted(new IrConvert(IrType.I32, next, IrConversion.Saturate)), Is.InstanceOf<IrConvert>().With.Property("Operand").Property("Type").EqualTo(IrType.F64), "a saturation is a float's");
      Assert.That(Converted(new IrConvert(IrType.I32, Bin(IrBinaryOp.Multiply, R(_i), F64(0)), IrConversion.Saturate)), Is.InstanceOf<IrConvert>().With.Property("Operand").Property("Type").EqualTo(IrType.I64), "one that fits is not");
      Assert.That(Converted(Index(Add(next, R(_x)))), Is.InstanceOf<IrConvert>().With.Property("Operand").Property("Type").EqualTo(IrType.F64), "with a float");
    });
  }

  private static IEnumerable<TestCaseData> Floats() {
    var bound = Less(R(_i), F64(4));
    TestCaseData Case(string name, IrExpr first, IrExpr condition, IrStmt step, params IrStmt[] body) => new TestCaseData(Module(new IrDeclare(_i, first), For(condition, step, body))).SetName($"AFloatStaysOne({name})");
    // Nothing else tells -0 from 0 (#4331).
    var sign = new IrIf(Less(Bin(IrBinaryOp.Divide, F64(1), R(_i)), F64(0)), Block(new IrAssign(_s, I(7))), null);
    yield return Case("a step of a half", F64(0), bound, Step(_i, 0.5), Sum(R(_i)));
    yield return Case("from a half", F64(0.5), bound, Step(_i, 1));
    yield return Case("from NaN", F64(double.NaN), bound, Step(_i, 1));
    yield return Case("from 2^53", F64(9007199254740992.0), bound, Step(_i, 1));
    yield return Case("from -0", F64(-0.0), bound, Step(_i, 1), sign);
    yield return Case("a parameter as the bound", F64(0), Less(R(_i), R(_x)), Step(_i, 1), Sum(R(_i)));
    yield return Case("from a parameter", R(_x), bound, Step(_i, 1));
    yield return Case("halved", F64(3), Bin(IrBinaryOp.Greater, R(_i), F64(1)), new IrAssign(_i, Bin(IrBinaryOp.Divide, R(_i), F64(2))));
    yield return Case("a condition that compares nothing", F64(0), new IrUnary(IrUnaryOp.LogicalNot, Bin(IrBinaryOp.GreaterOrEqual, R(_i), F64(4))), Step(_i, 1), Sum(R(_i)));
    yield return Case("a second write", F64(0), bound, Step(_i, 1), Step(_i, 1));
    yield return Case("the other bound", F64(3), Bin(IrBinaryOp.LogicalAnd, bound, Bin(IrBinaryOp.Greater, Add(R(_i), F64(0)), F64(0))), Step(_i, -1));
    yield return Case("a write in a value", F64(0), bound, new IrAssign(_s, new IrBlockValue(Block(Step(_i, 1)), I(1))));
    yield return Case("-0 of a product", F64(1), bound, new IrAssign(_i, Bin(IrBinaryOp.Multiply, Add(R(_i), F64(3)), Bin(IrBinaryOp.Multiply, F64(0), Add(Float(new IrBinary(IrBinaryOp.And, R(_n), I(0))), F64(-1))))), sign, new IrIf(Bin(IrBinaryOp.Equal, R(_i), F64(0)), Block(new IrBreak()), null));
    yield return Case("bound in an expression", F64(0), Less(new IrBind(_i, Add(R(_i), F64(1))), F64(4)), new IrAssign(_s, Add(R(_s), I(1))));
    yield return Case("stepped in an expression", F64(0), Less(new IrStep(R(_i), true, true, false), F64(4)), new IrAssign(_s, Add(R(_s), I(1))));
  }

  [TestCaseSource(nameof(Floats))]
  public void AFloatStaysOne(IrModule module) {
    Assert.That(Counter(module), Is.EqualTo(IrType.F64));
    Assert.That(CppWholeNumbers.Run(module), Is.SameAs(module));
  }

  /// <summary>The product of a counter and a counter that reaches 2^53 is no whole number any more.</summary>
  [Test]
  public void AnIntervalThatReachesTheLimit_IsNone() {
    IrModule To(double factor) => Module(new IrDeclare(_j, Bin(IrBinaryOp.Multiply, Float(new IrArrayLength(new IrNewArray(_a.Type, I(1)))), F64(factor))), new IrDeclare(_i, F64(0)), For(Less(R(_i), R(_j)), Step(_i, 1), Sum(R(_i))));
    Assert.Multiple(() => {
      Assert.That(Counter(To(4)), Is.EqualTo(IrType.I64));
      Assert.That(Lowered(To(4194304)).Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.I64), "(2^31 - 1) * 2^22");
      Assert.That(Lowered(To(4194305)).Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.F64), "past 2^53");
    });
  }

  [Test]
  public void WhatAClosureOrALoopOverElementsWrites_StaysAFloat() {
    var loop = new IrStmt[] { new IrDeclare(_i, F64(0)), For(Less(R(_i), F64(4)), Step(_i, 1), Sum(R(_i))) };
    var seen = new IrExprStmt(new IrInvoke(IrType.F64, IrLambda.Of([], IrType.F64, [], Block(new IrReturn(R(_i)))), []));
    var list = L("l", IrType.List(IrType.F64));
    var element = new IrForEachCollection(R(list), EnumerationMode.Live, _i, null, Block());
    var numbers = new IrForEachSequence(_i, new IrArraySequence(new IrNewArray(IrType.Array(IrType.F64), I(2))), Block());
    var passed = new IrExprStmt(new IrCall("g", IrType.F64, [new IrRef(R(_i))]));
    Assert.Multiple(() => {
      Assert.That(Lowered(Module([.. loop, seen])).Locals, Does.Contain(_i));
      Assert.That(Lowered(new IrModule("M", [Function("f", IrType.Void, [list, _s], [.. loop, element])])).Locals, Does.Contain(_i));
      Assert.That(Lowered(Module([.. loop, numbers])).Locals, Does.Contain(_i));
      Assert.That(Lowered(Module([.. loop, passed])).Locals, Does.Contain(_i));
      Assert.That(Lowered(Module(loop)).Locals, Does.Not.Contain(_i));
    });
  }

  /// <summary>The variables a pass has of its own are those of the loop, whatever their type.</summary>
  [Test]
  public void TheVariablesOfEachPass_AreRetyped() {
    var module = Module(new IrDeclare(_i, F64(0)), For(Less(R(_i), F64(4)), Step(_i, 1), Sum(R(_i))) with { PerIteration = [_i, _s] });
    Assert.That(Counter(module), Is.EqualTo(IrType.I32));
    Assert.That(Lowered(module).Body.Statements.OfType<IrFor>().Single().PerIteration, Is.EqualTo(new[] { L("i", IrType.I32), _s }));
  }

  [Test]
  public void ANamesake_KeepsItsName() {
    var other = L("i", IrType.I32);
    var module = Module(Block(new IrDeclare(other, R(_n)), new IrAssign(_s, R(other))), Block(new IrDeclare(_i, F64(0)), For(Less(R(_i), F64(4)), Step(_i, 1), Sum(R(_i)))));
    var lowered = Lowered(module);
    Assert.That(lowered.Locals, Is.EqualTo(new[] { _s, other, L("i$2", IrType.I32) }));
    Assert.That(Ran(new IrModule("M", [lowered]), 5), Is.EqualTo(Ran(module, 5)));
  }

  /// <summary><c>i &lt; 0</c> inside the loop, as <c>substr</c> asks of its first argument.</summary>
  [Test]
  public void AComparisonTheIntervalsDecide_IsItsAnswer() {
    var index = new IrConvert(IrType.I32, R(_i), IrConversion.Saturate);
    IrExpr Kept(IrExpr condition) {
      var module = Module(new IrDeclare(_i, F64(0)), For(Less(R(_i), F64(4)), Step(_i, 1), new IrIf(condition, Block(Sum(R(_i))), Block(Sum(F64(7))))));
      Counter(module);
      return ((IrIf)Lowered(module).Body.Statements.OfType<IrFor>().Single().Body.Statements[0]).Condition;
    }

    IrConst yes = C(IrType.Bool, 1), no = C(IrType.Bool, 0);
    Assert.Multiple(() => {
      foreach (var (op, below, first, last, above) in new (IrBinaryOp, IrConst?, IrConst?, IrConst?, IrConst?)[] {
        (IrBinaryOp.Less, no, no, null, yes), (IrBinaryOp.LessOrEqual, no, null, yes, yes), (IrBinaryOp.Greater, yes, null, no, no),
        (IrBinaryOp.GreaterOrEqual, yes, yes, null, no), (IrBinaryOp.Equal, no, null, null, no), (IrBinaryOp.NotEqual, yes, null, null, yes)
      })
        foreach (var (bound, answer) in new[] { (-1, below), (0, first), (3, last), (4, above) }) {
          Assert.That(Kept(Bin(op, index, I(bound))), answer is null ? Is.InstanceOf<IrBinary>() : Is.EqualTo(answer), $"{op} {bound}");
          Assert.That(Kept(Bin(op, R(_i), F64(bound))), answer is null ? Is.InstanceOf<IrBinary>() : Is.EqualTo(answer), $"{op} {bound}.0");
        }

      var reads = new IrArrayLength(new IrNewArray(_a.Type, R(_n)));
      Assert.That(Kept(Bin(IrBinaryOp.GreaterOrEqual, reads, I(0))), Is.InstanceOf<IrBinary>(), "makes an array, which may trap");
      Assert.That(Kept(Bin(IrBinaryOp.GreaterOrEqual, Add(Float(new IrArrayLength(new IrNewArray(_a.Type, I(1)))), F64(1)), F64(0))), Is.InstanceOf<IrBinary>(), "inside a sum");
      Assert.That(Kept(Bin(IrBinaryOp.GreaterOrEqual, Add(Float(R(_n)), F64(3e9)), F64(0))), Is.EqualTo(yes), "a sum");
      foreach (var (op, answer) in new[] { (IrBinaryOp.Equal, yes), (IrBinaryOp.NotEqual, no), (IrBinaryOp.Less, no), (IrBinaryOp.LessOrEqual, yes), (IrBinaryOp.Greater, no), (IrBinaryOp.GreaterOrEqual, yes) })
        Assert.That(Kept(Bin(op, Float(index), R(_i))), Is.EqualTo(answer), $"trunc(i) {op} i");
      Assert.That(Kept(Bin(IrBinaryOp.GreaterOrEqual, Index(R(_x)), I(int.MinValue))), Is.InstanceOf<IrBinary>(), "a conversion that may trap");
      Assert.That(Kept(Bin(IrBinaryOp.GreaterOrEqual, Index(R(_i)), I(0))), Is.EqualTo(yes), "one that does not");
    });
  }

  /// <summary>Loops in loops with bounds, steps and conditions drawn at random give what they gave, whatever became an integer.</summary>
  [Test]
  public void RandomLoops_GiveWhatTheyGave() {
    var random = new Random(3121);
    var passes = L("p", IrType.I32);
    IrLocal[] counters = [_i, _j];
    IrExpr Value(int depth) => random.Next(depth > 0 ? 8 : 4) switch {
      0 => F64(random.Next(-4, 9)),
      1 => R(counters[random.Next(2)]),
      2 => random.Next(4) == 0 ? F64(random.Next(9) / 2.0) : Float(R(_n)),
      3 => random.Next(6) == 0 ? R(_x) : F64(new[] { 0, -0.0, 2147483647, -2147483648, 4294967296 }[random.Next(5)]),
      7 => Cut(random.Next(2) == 0 ? IrIntrinsicOp.Floor : IrIntrinsicOp.Truncate, Value(depth - 1), Value(depth - 1)),
      var op => Bin(op == 4 ? IrBinaryOp.Add : op == 5 ? IrBinaryOp.Subtract : IrBinaryOp.Multiply, Value(depth - 1), Value(depth - 1))
    };
    IrExpr Condition(IrLocal counter) {
      var op = (IrBinaryOp)random.Next((int)IrBinaryOp.Equal, (int)IrBinaryOp.GreaterOrEqual + 1);
      IrExpr comparison = random.Next(2) == 0 ? Bin(op, R(counter), Value(1)) : Bin(op, Value(1), R(counter));
      return random.Next(3) switch { 0 => Bin(IrBinaryOp.LogicalAnd, comparison, Bin(IrBinaryOp.Less, Value(1), Value(1))), 1 => Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.NotEqual, Value(1), F64(3)), comparison), _ => comparison };
    }

    // The bits of a value, so that -0 is told from 0.
    IrStmt Seen(IrExpr value) => new IrAssign(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(31)), new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [value]))));
    IrStmt Loop(IrLocal counter, int depth) {
      var step = new IrAssign(counter, random.Next(4) == 0 ? Value(2) : Bin(random.Next(3) == 0 ? IrBinaryOp.Subtract : IrBinaryOp.Add, R(counter), F64(random.Next(1, 4))));
      var body = new List<IrStmt> { new IrAssign(passes, Add(R(passes), I(1))), new IrIf(Bin(IrBinaryOp.Greater, R(passes), I(60)), Block(new IrReturn(R(_s))), null), Seen(R(counter)), new IrIf(Condition(counter), Block(Seen(Value(1))), null) };
      if (random.Next(5) == 0)
        body.Add(new IrAssign(counter, Value(1)));
      if (depth > 0)
        body.Add(Loop(counters[random.Next(2)], depth - 1));
      if (random.Next(2) == 0)
        return new IrFor(Condition(counter), Block([.. body]), Block(step));

      return new IrWhile(Condition(counter), Block([.. body, step]));
    }

    var changed = 0;
    for (var round = 0; round < 200; ++round) {
      var module = Module(new IrDeclare(passes, I(0)), new IrDeclare(_i, random.Next(3) == 0 ? Float(R(_n)) : F64(random.Next(-4, 9))), new IrDeclare(_j, F64(random.Next(-3, 4))), Loop(_i, random.Next(2)), Loop(_j, random.Next(2)), Seen(R(_i)), Seen(R(_j)));
      var lowered = CppWholeNumbers.Run(module);
      if (ReferenceEquals(lowered, module))
        continue;

      ++changed;
      Assert.That(IrVerifier.Verify(lowered), Is.Empty);
      foreach (var argument in new[] { -3, 0, 5, int.MaxValue, int.MinValue })
        Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), () => $"round {round}, f({argument})\n{module.Functions[0]}\n{lowered.Functions[0]}");
    }

    Assert.That(changed, Is.GreaterThan(25));
  }

  // ---- Positions: variables stepped by loops something else bounds ---------------------

  private static readonly IrLocal _k = L("k", IrType.I32);

  private static IrLocal Position(IrModule module) => Lowered(module).Locals.Single(local => local.Name == "j");

  /// <summary>The type of the position <c>j</c> afterwards, the module well typed and its results those of before.</summary>
  private static IrType Stepped(IrModule module, params int[] arguments) {
    var lowered = CppWholeNumbers.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var argument in arguments.Length > 0 ? arguments : [0, 1, 2, 7])
      Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");

    return Position(module).Type;
  }

  private static IrModule Walk(IrExpr first, IrStmt loop) => Module(new IrDeclare(_j, first), new IrDeclare(_k, I(0)), loop);

  private static IrAssign Next(int by = 1) => new(_k, Add(R(_k), I(by)));

  [Test]
  public void APositionInALoopSomethingElseBounds_IsAnInteger() => Assert.Multiple(() => {
    var below = Less(R(_k), R(_n));
    Assert.That(Stepped(Walk(F64(0), For(below, Next(), Sum(R(_j)), Step(_j, 4)))), Is.EqualTo(IrType.I64), "below an i32");
    Assert.That(Stepped(Walk(F64(0), For(Less(R(_k), I(24)), Next(), Sum(R(_j)), Step(_j, 4), Sum(R(_j)), Step(_j, 4)))), Is.EqualTo(IrType.I32), "twice in a pass");
    Assert.That(Stepped(Walk(F64(9), For(Less(R(_k), I(24)), Next(), Sum(R(_j)), new IrExprStmt(new IrStep(R(_j), false, true, false))))), Is.EqualTo(IrType.I32), "j--");
    Assert.That(Stepped(Walk(F64(0), new IrWhile(below, Block(new IrIf(Less(R(_k), I(3)), Block(Step(_j, 2)), null), Sum(R(_j)), Next())))), Is.EqualTo(IrType.I64), "a while, in some passes");
    Assert.That(Stepped(Walk(F64(0), new IrFor(below, Block(Sum(R(_j))), Block(Next(), Step(_j, 16))))), Is.EqualTo(IrType.I64), "beside the step");
    Assert.That(Stepped(Walk(F64(0), For(Bin(IrBinaryOp.Greater, I(24), R(_k)), Next(5), Sum(R(_j)), new IrAssign(_j, Add(F64(1), R(_j)))))), Is.EqualTo(IrType.I32), "1 + j");
    Assert.That(Stepped(Walk(F64(0), For(Less(R(_k), I(24)), Next(), Sum(R(_j)), new IrAssign(_j, Bin(IrBinaryOp.Subtract, R(_j), F64(3)))))), Is.EqualTo(IrType.I32), "j - 3");
    Assert.That(Stepped(Module(new IrDeclare(_j, F64(0)), new IrDeclare(_i, F64(0)), For(Less(R(_i), F64(6)), Step(_i, 1), Sum(R(_j)), Step(_j, 7)))), Is.EqualTo(IrType.I32), "a float counter");
    foreach (var up in new[] { true, false })
      Assert.That(Stepped(Module(new IrDeclare(_j, F64(0)), new IrDeclare(_k, I(up ? 0 : 6)), For(Bin(up ? IrBinaryOp.Less : IrBinaryOp.Greater, R(_k), I(up ? 6 : 0)), new IrExprStmt(new IrStep(R(_k), up, true, false)), Sum(R(_j)), Step(_j, 7)))), Is.EqualTo(IrType.I32), "k++, k--");
    Assert.That(Stepped(Module(new IrDeclare(_j, F64(0)), Step(_j, 1), Sum(R(_j)))), Is.EqualTo(IrType.I32), "in no loop");
  });

  /// <summary><c>for (let r = 0, k = 0; r &lt; 4; r++, k += 2)</c> is a <c>while</c> with two statements at its end.</summary>
  [Test]
  public void AStepAnywhereInTheBodyOfAWhile_Counts() => Assert.Multiple(() => {
    var both = Module(new IrDeclare(_i, F64(0)), new IrDeclare(_j, F64(0)), new IrWhile(Less(R(_i), F64(4)), Block(Sum(R(_i)), Sum(R(_j)), Step(_i, 1), Step(_j, 2))));
    Assert.That(Counter(both), Is.EqualTo(IrType.I32));
    Assert.That(Stepped(both), Is.EqualTo(IrType.I32));
    Assert.That(Counter(Module(new IrDeclare(_i, F64(0)), new IrWhile(Less(R(_i), F64(4)), Block(Step(_i, 1), Sum(R(_i)))))), Is.EqualTo(IrType.I32), "first");
    Assert.That(Stepped(Walk(F64(0), new IrWhile(Less(R(_k), I(5)), Block(Next(), Sum(R(_j)), Step(_j, 1))))), Is.EqualTo(IrType.I32), "first, of an i32");
    // Behind the step the condition holds no longer: i is 2^31 there.
    var end = Module(new IrDeclare(_i, F64(int.MaxValue - 1.0)), new IrWhile(Less(R(_i), F64(int.MaxValue)), Block(Step(_i, 2), new IrIf(Bin(IrBinaryOp.Greater, R(_i), F64(int.MaxValue)), Block(new IrAssign(_s, I(1))), null))));
    Assert.That(Counter(end), Is.EqualTo(IrType.I64), "past the condition");
  });

  /// <summary>The passes of loops in one another multiply; those outside the declaration do not count.</summary>
  [Test]
  public void ThePassesOfNestedLoops_Multiply() {
    IrFor Inner(IrExpr bound) => For(Less(R(_k), bound), Next(), Sum(R(_j)), Step(_j, 1));
    IrModule Nested(IrExpr outer, IrExpr inner) => Module(new IrDeclare(_j, F64(0)), new IrDeclare(_i, F64(0)), For(Less(R(_i), outer), Step(_i, 1), Block(new IrDeclare(_k, I(0)), Inner(inner))));
    IrModule Fresh(IrExpr outer) => Module(new IrDeclare(_i, F64(0)), For(Less(R(_i), outer), Step(_i, 1), Block(new IrDeclare(_j, F64(0)), new IrDeclare(_k, I(0)), Inner(R(_n)))));
    Assert.Multiple(() => {
      Assert.That(Stepped(Nested(F64(16), I(8))), Is.EqualTo(IrType.I32));
      Assert.That(Stepped(Nested(F64(16), R(_n))), Is.EqualTo(IrType.I64));
      Assert.That(Stepped(Nested(Float(R(_n)), R(_n))), Is.EqualTo(IrType.F64), "2^62 passes");
      Assert.That(Stepped(Fresh(Float(R(_n)))), Is.EqualTo(IrType.I32), "declared anew in each pass");
    });
  }

  /// <summary>(2^31 - 1) passes of a step: 2^22 stays below 2^53, 2^23 does not.</summary>
  [TestCase(1, "i32")]
  [TestCase(2, "i64")]
  [TestCase(4194304, "i64")]
  [TestCase(8388608, "f64")]
  public void TheLengthOfTheWay_GivesTheType(double by, string type)
    => Assert.That(Stepped(Walk(F64(0), For(Less(R(_k), R(_n)), Next(), Sum(R(_j)), Step(_j, by)))).ToString(), Is.EqualTo(type));

  /// <summary><c>ek[j++]</c>: the step is one of the integer, its value the one from before or after it.</summary>
  [Test]
  public void AStepInsideAnExpression_IsOneOfTheInteger() {
    IrStep Stepping(bool postfix, IrLocal? local = null) => new(R(local ?? _j), true, postfix, false);
    IrModule Reading(params IrExpr[] values) => Walk(F64(0), For(Less(R(_k), I(5)), Next(), [.. values.Select(value => Sum(value))]));
    Assert.Multiple(() => {
      Assert.That(Stepped(Reading(Stepping(true), Stepping(false))), Is.EqualTo(IrType.I32));
      Assert.That(Stepped(Reading(Add(Add(R(_j), Stepping(true)), Bin(IrBinaryOp.Multiply, R(_j), F64(8))))), Is.EqualTo(IrType.I32), "read around the step");
      Assert.That(Stepped(Reading(Add(Stepping(true), R(_x)))), Is.EqualTo(IrType.F64), "with a float");
      Assert.That(Stepped(Walk(F64(0), For(Less(R(_k), R(_n)), Next(), Sum(Stepping(true))))), Is.EqualTo(IrType.I32), "below an i32");
      // The step behind the comparison in the same condition: what was compared is the value from before it.
      var behind = Bin(IrBinaryOp.LogicalAnd, Less(R(_j), F64(4)), Less(Index(Stepping(false)), I(9)));
      Assert.That(Stepped(Walk(F64(0), For(behind, Next(), Sum(R(_j))))), Is.EqualTo(IrType.F64), "in the condition of a loop");
      var inside = Bin(IrBinaryOp.LogicalAnd, Less(R(_j), F64(4)), Bin(IrBinaryOp.Equal, Add(Bin(IrBinaryOp.Multiply, Stepping(true), F64(0)), R(_j)), F64(4)));
      Assert.That(Stepped(Walk(F64(0), For(Less(R(_k), I(5)), Next(), new IrIf(inside, Block(Sum(F64(7))), null), Sum(Stepping(true))))), Is.EqualTo(IrType.I32), "a comparison the step ends");
      Assert.That(Stepped(Walk(F64(0), Block(new IrDeclare(_i, F64(0)), For(Less(R(_i), F64(6)), Step(_i, 1), Sum(Stepping(true, _i)), Sum(R(_j)), Step(_j, 1))))), Is.EqualTo(IrType.F64), "a counter stepped twice bounds nothing");
    });
  }

  private static IEnumerable<TestCaseData> Unbounded() {
    var below = Less(R(_k), I(5));
    IrStmt[] body = [Sum(R(_j)), Step(_j, 1)];
    TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetName($"AWayNothingBounds_StaysAFloat({name})");
    yield return Case("a parameter as the bound", Module(new IrDeclare(_j, F64(0)), new IrDeclare(_i, F64(0)), For(Less(R(_i), R(_x)), Step(_i, 1), body)));
    yield return Case("a counter that may wrap", Walk(F64(0), For(Less(R(_k), Add(I(5), Bin(IrBinaryOp.And, R(_n), I(0)))), Next(2), body)));
    yield return Case("up to the largest", Walk(F64(0), For(Bin(IrBinaryOp.LessOrEqual, R(_k), Add(I(5), Bin(IrBinaryOp.And, R(_n), I(0)))), Next(), body)));
    yield return Case("a counter written twice", Walk(F64(0), For(below, Next(), [.. body, new IrIf(Bin(IrBinaryOp.Equal, R(_k), I(2)), Block(Next()), null)])));
    yield return Case("a counter that turns away", Walk(F64(0), For(Bin(IrBinaryOp.LogicalAnd, Less(R(_k), I(5)), Bin(IrBinaryOp.Greater, R(_j), F64(-1))), Next(0), [.. body, new IrIf(Bin(IrBinaryOp.Greater, R(_j), F64(3)), Block(new IrBreak()), null)])));
    yield return Case("a while with continue", Walk(F64(0), new IrWhile(below, Block([.. body, new IrIf(Bin(IrBinaryOp.LessOrEqual, R(_j), F64(3)), Block(new IrContinue()), null), Next()]))));
    yield return Case("a while that steps in some passes", Walk(F64(0), new IrWhile(below, Block([.. body, new IrIf(Bin(IrBinaryOp.Greater, R(_j), F64(2)), Block(Next()), null)]))));
    yield return Case("a counter stepped in an expression", Walk(F64(0), For(below, Next(), [.. body, new IrAssign(_s, Add(R(_s), new IrStep(R(_k), true, true, false)))])));
    yield return Case("a do", Walk(F64(0), new IrDoWhile(Block([.. body, Next()]), below)));
    yield return Case("a step in the condition", Walk(F64(0), For(Bin(IrBinaryOp.LogicalAnd, below, new IrBlockValue(Block(Step(_j, 1)), C(IrType.Bool, 1))), Next(), Sum(R(_j)))));
    yield return Case("a step of a half", Walk(F64(0), For(below, Next(), Step(_j, 0.5), Sum(new IrBinary(IrBinaryOp.Multiply, R(_j), F64(2))))));
    yield return Case("from a parameter", Walk(R(_x), For(below, Next(), body)));
    yield return Case("doubled", Walk(F64(1), For(below, Next(), Sum(R(_j)), new IrAssign(_j, Add(R(_j), R(_j))))));
    yield return Case("no use as an integer", Walk(F64(0), For(below, Next(), Step(_j, 1), new IrIf(Less(R(_j), R(_x)), Block(Sum(F64(1))), null))));
    yield return Case("a counter a closure sees", Walk(F64(0), Block(new IrExprStmt(new IrInvoke(IrType.I32, IrLambda.Of([], IrType.I32, [], Block(new IrReturn(R(_k)))), [])), For(below, Next(), body))));
  }

  [TestCaseSource(nameof(Unbounded))]
  public void AWayNothingBounds_StaysAFloat(IrModule module) => Assert.That(Stepped(module), Is.EqualTo(IrType.F64));

  /// <summary>Positions moved by steps, bounds and conditions drawn at random give what they gave.</summary>
  [Test]
  public void RandomWays_GiveWhatTheyGave() {
    var random = new Random(3135);
    var passes = L("p", IrType.I32);
    IrLocal[] counters = [_k, L("m", IrType.I32)];
    IrExpr Whole() => random.Next(12) switch { 0 => R(_n), 1 => new IrBinary(IrBinaryOp.And, R(_n), I(7)), _ => I(random.Next(-3, 7)) };
    IrStmt Move() => random.Next(12) switch {
      0 => new IrExprStmt(new IrStep(R(_j), random.Next(2) == 0, true, false)),
      1 => new IrAssign(_j, Add(Float(Whole()), R(_j))),
      2 => new IrAssign(_j, Bin(IrBinaryOp.Subtract, R(_j), F64(random.Next(9)))),
      4 => Sum(Bin(IrBinaryOp.Subtract, new IrStep(R(_j), random.Next(2) == 0, random.Next(2) == 0, false), R(_j))),
      3 => new IrAssign(_j, random.Next(2) == 0 ? Float(Whole()) : F64(random.Next(3) * 1073741824.0)),
      _ => Step(_j, random.Next(4) == 0 ? 1073741824 : random.Next(-4, 9))
    };
    IrStmt Loop(int depth) {
      var counter = counters[depth];
      var by = random.Next(1, 4) * (random.Next(4) == 0 ? -1 : 1);
      var condition = Bin(by > 0 ? random.Next(3) == 0 ? IrBinaryOp.LessOrEqual : IrBinaryOp.Less : random.Next(3) == 0 ? IrBinaryOp.GreaterOrEqual : IrBinaryOp.Greater, R(counter), Whole());
      IrStmt next = Math.Abs(by) == 1 ? new IrExprStmt(new IrStep(R(counter), by > 0, true, false)) : new IrAssign(counter, Add(R(counter), I(by)));
      var body = new List<IrStmt> { new IrAssign(passes, Add(R(passes), I(1))), new IrIf(Bin(IrBinaryOp.Greater, R(passes), I(60)), Block(new IrReturn(R(_s))), null), Sum(R(_j)) };
      if (random.Next(4) == 0)
        body.Add(new IrAssign(_j, F64(random.Next(5))));
      body.Add(random.Next(3) == 0 ? new IrIf(Less(R(_s), I(random.Next(-99, 99))), Block(Move()), null) : Move());
      if (depth == 0 && random.Next(2) == 0)
        body.Add(Loop(1));
      if (random.Next(12) == 0)
        body.Add(new IrAssign(counter, Whole()));
      IrStmt loop = random.Next(3) switch { 0 => new IrWhile(condition, Block([.. body, next])), 1 => random.Next(2) == 0 ? new IrFor(condition, Block([.. body]), Block(next, Move())) : new IrWhile(condition, Block([.. body, next, Move()])), _ => new IrFor(condition, Block([.. body]), Block(next)) };
      return Block(new IrDeclare(counter, Whole()), loop, Sum(R(_j)));
    }

    var changed = 0;
    for (var round = 0; round < 200; ++round) {
      var module = Module(new IrDeclare(passes, I(0)), new IrDeclare(_j, F64(random.Next(-4, 9))), Loop(0), Loop(0));
      var lowered = CppWholeNumbers.Run(module);
      if (ReferenceEquals(lowered, module))
        continue;

      ++changed;
      Assert.That(IrVerifier.Verify(lowered), Is.Empty);
      foreach (var argument in new[] { -3, 0, 5, int.MaxValue, int.MinValue })
        Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), () => $"round {round}, f({argument})\n{module.Functions[0]}\n{lowered.Functions[0]}");
    }

    Assert.That(changed, Is.GreaterThan(60));
  }

  [Test]
  public void AModuleWithoutCounters_IsItself() {
    var module = new IrModule("M", [Function("f", IrType.I32, [_n], new IrReturn(R(_n)))]);
    Assert.That(CppWholeNumbers.Run(module), Is.SameAs(module));
    Assert.That(() => CppWholeNumbers.Run(null!), Throws.ArgumentNullException);
  }

  private static string Translated(TargetPassOptions? passes) {
    var module = CppEmitter.Legalize(JavaScriptFrontend.Import("Hex.mjs", "export function hex(k) { k = k | 0; let n = 0; const s = '0a1b2c'; for (let i = 0; i < s.length; i += 2) n = (n * 31 + parseInt(s.substr(i, 2), 16)) | 0; return n + k; }").Module!,
      () => PrecomputedImplementations.Module, passes: passes);
    return CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
  }

  [Test]
  public void TheOptions_SwitchItOff() => Assert.Multiple(() => {
    Assert.That(Translated(null), Does.Not.Contain("double i = "));
    Assert.That(Translated(TargetPassOptions.None), Does.Contain("double i = "));
    Assert.That(Translated(new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Does.Contain("double i = "));
  });

  // ---- The test of an index -----------------------------------------------------------

  private static IrConvert Sat(IrExpr value) => new(IrType.I32, value, IrConversion.Saturate);

  /// <summary>The test the JavaScript frontend writes in front of a read: <c>length &gt; u32(sat(i)) &amp;&amp; f64(sat(i)) == i</c>.</summary>
  private static IrBinary Test(IrExpr length, IrExpr index)
    => Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, length), new IrConvert(IrType.U32, Sat(index))), Bin(IrBinaryOp.Equal, Float(Sat(index)), index));

  /// <summary><c>a[index] | 0</c> of an array of five.</summary>
  private static IrConditional Read(IrExpr index) => new(Test(new IrArrayLength(R(_a)), index), new IrArrayLoad(R(_a), Sat(index)), I(77));

  private static IrAssign Mix(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), value));

  private static IrStmt[] Array => [new IrDeclare(_a, new IrNewArray(_a.Type, I(5))), .. Enumerable.Range(0, 5).Select(at => new IrStore(R(_a), I(at), I(at * 7 + 1)))];

  /// <summary>The read as it is afterwards in a loop from a number up to the argument, by two unless said otherwise.</summary>
  private static IrConditional Tested(IrExpr index, double first = 0, double by = 2, params int[] arguments) {
    var module = Module([.. Array, new IrDeclare(_i, F64(first)), For(Less(R(_i), Float(R(_n))), Step(_i, by), Mix(Read(index)))]);
    Assert.That(Counter(module, arguments.Length > 0 ? arguments : [0, 1, 5, 6, 7, 11]), Is.EqualTo(IrType.I64));
    return IrTree.Nodes(Lowered(module).Body).OfType<IrConditional>().Single();
  }

  [Test]
  public void TheTestOfAnIndex_ComparesIntegers() {
    IrExpr i = R(L("i", IrType.I64)), length = new IrConvert(IrType.I64, new IrArrayLength(R(_a)));
    // Compared with 64 bits, which hold the last step; inside the array it is an index of 32.
    void Is_(IrConditional read, Func<IrExpr, IrType, IrExpr> index, bool mayBeNegative, string what) {
      var wide = index(i, IrType.I64);
      Assert.That(read.Condition, Is.EqualTo(mayBeNegative ? Bin(IrBinaryOp.LogicalAnd, Less(wide, length), Bin(IrBinaryOp.GreaterOrEqual, wide, I64(0))) : Less(wide, length)), what);
      Assert.That(((IrArrayLoad)read.WhenTrue).Index, Is.EqualTo(index(new IrConvert(IrType.I32, i), IrType.I32)), what);
    }

    Assert.Multiple(() => {
      Assert.That(((IrArrayLoad)Tested(R(_i)).WhenTrue).Index, Is.EqualTo(new IrConvert(IrType.I32, i)));
      Is_(Tested(Add(R(_i), F64(2))), (counter, type) => Add(counter, C(type, 2)), false, "i + 2");
      Is_(Tested(Add(F64(2), R(_i))), (counter, type) => Add(C(type, 2), counter), false, "2 + i");
      Is_(Tested(Bin(IrBinaryOp.Subtract, R(_i), F64(-3))), (counter, type) => Bin(IrBinaryOp.Subtract, counter, C(type, -3)), false, "i - -3");
      Is_(Tested(Add(R(_i), F64(2)), -4), (counter, type) => Add(counter, C(type, 2)), true, "from below 0");
    });
  }

  /// <summary>Only an index that may be below 0 is compared with it.</summary>
  [Test]
  public void AnIndexBelow0_IsTestedForIt() => Assert.Multiple(() => {
    foreach (var (first, negative) in new[] { (0.0, true), (1.0, false) }) {
      var condition = (IrBinary)Tested(Bin(IrBinaryOp.Subtract, R(_i), F64(1)), first).Condition;
      Assert.That(condition.Op, Is.EqualTo(negative ? IrBinaryOp.LogicalAnd : IrBinaryOp.Less), $"i - 1 from {first}");
      Assert.That(IrTree.Nodes(condition).Any(node => node.Type.IsFloat), Is.False);
    }
  });

  /// <summary>The counter passes 2^31, so an index wrapped to 32 bits would be back in the array.</summary>
  [Test]
  public void AnIndexPast32Bits_DoesNotWrap() {
    var module = Module([.. Array, new IrDeclare(_i, F64(0)), For(Less(R(_i), Bin(IrBinaryOp.Multiply, Float(R(_n)), F64(8))), Step(_i, 2147483648), Mix(Read(Add(R(_i), F64(1)))))]);
    Assert.That(Counter(module, 0, 1, 1 << 30, int.MaxValue), Is.EqualTo(IrType.I64));
    var test = (IrBinary)IrTree.Nodes(Lowered(module).Body).OfType<IrConditional>().Single().Condition;
    Assert.That((test.Op, test.Left.Type), Is.EqualTo((IrBinaryOp.Less, IrType.I64)), "tested before it is narrowed");
  }

  /// <summary>A length that does something does it where the index is below 0 as well.</summary>
  [Test]
  public void ALengthWithAnEffect_IsEvaluatedFirst() {
    var made = new IrBlockValue(Block(new IrAssign(_s, Add(R(_s), I(1000)))), R(_a));
    IrExpr Condition(double first) {
      var read = Read(Add(R(_i), F64(2))) with { Condition = Test(new IrArrayLength(made), Add(R(_i), F64(2))) };
      var module = Module([.. Array, new IrDeclare(_i, F64(first)), For(Less(R(_i), Float(R(_n))), Step(_i, 2), Mix(read))]);
      Assert.That(Counter(module, 0, 1, 5, 9), Is.EqualTo(IrType.I64));
      return IrTree.Nodes(Lowered(module).Body).OfType<IrConditional>().Single().Condition;
    }

    Assert.Multiple(() => {
      Assert.That(Condition(0), Is.InstanceOf<IrBinary>().With.Property("Op").EqualTo(IrBinaryOp.Less));
      Assert.That(((IrBinary)Condition(-6)).Left, Is.InstanceOf<IrBinary>().With.Property("Op").EqualTo(IrBinaryOp.Less));
    });
  }

  /// <summary>The index of a list and of a view, tested the same way.</summary>
  [Test]
  public void TheLengthOfAListOrAView_IsALength() {
    var list = L("l", IrType.List(IrType.I32));
    var index = Add(R(_i), F64(2));
    var count = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]);
    var read = new IrConditional(Test(count, index), new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(list), Sat(index)]), I(0));
    var lowered = Lowered(new IrModule("M", [Function("f", IrType.I32, [list, _n], new IrDeclare(_s, I(0)), new IrDeclare(_i, F64(0)), For(Less(R(_i), Float(R(_n))), Step(_i, 2), Mix(read)), new IrReturn(R(_s)))]));
    var condition = (IrBinary)IrTree.Nodes(lowered.Body).OfType<IrConditional>().Single().Condition;
    Assert.That((condition.Op, condition.Left), Is.EqualTo((IrBinaryOp.Less, (IrExpr)Add(R(L("i", IrType.I64)), C(IrType.I64, 2)))));
    Assert.That(((IrConvert)condition.Right).Operand, Is.InstanceOf<IrCollection>());

    IrModule Of(IrType type, Func<IrExpr, IrExpr> length) {
      var view = L("v", type);
      return new IrModule("M", [Function("f", IrType.I32, [view, _n], new IrDeclare(_s, I(0)), new IrDeclare(_i, F64(0)), For(Less(R(_i), Float(R(_n))), Step(_i, 2), Mix(new IrConditional(Test(length(R(view)), index), I(1), I(0)))), new IrReturn(R(_s)))]);
    }

    var viewed = Lowered(Of(IrType.Span(IrType.U8), view => new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view])));
    Assert.That(((IrBinary)IrTree.Nodes(viewed.Body).OfType<IrConditional>().Single().Condition).Op, Is.EqualTo(IrBinaryOp.Less));
  }

  /// <summary>An operator on the element it is written to is an assignment of its own at an index of 64 bits as well.</summary>
  [Test]
  public void AnOperatorOnAnElement_IsWrittenOnce() {
    IrStmt Set(IrBinaryOp op, IrExpr value) => new IrStore(R(_a), Index(R(_i)), Bin(op, new IrArrayLoad(R(_a), Index(R(_i))), value));
    var text = CppEmitter.Emit(CppWholeNumbers.Run(Module([.. Array, new IrDeclare(_i, F64(0)), For(Less(R(_i), Float(new IrArrayLength(R(_a)))), Step(_i, 2), Set(IrBinaryOp.Xor, R(_n)), Set(IrBinaryOp.Add, I(1)))]))).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.That(text, Does.Contain("ply_at(a, static_cast<std::int32_t>(i)) ^= n;").And.Contain("ply_at(a, static_cast<std::int32_t>(i)) += 1u;"));
  }

  private static IEnumerable<TestCaseData> OtherTests() {
    TestCaseData Case(string name, IrExpr condition) => new TestCaseData(condition).SetName($"AnotherTest_StaysAsItIs({name})");
    IrExpr next = Add(R(_i), F64(2)), length = new IrArrayLength(R(_a));
    var test = Test(length, next);
    yield return Case("a half", Test(length, Add(R(_i), F64(0.5))));
    yield return Case("a parameter", Test(length, Add(R(_i), R(_x))));
    yield return Case("another index compared", Bin(IrBinaryOp.LogicalAnd, test.Left, Bin(IrBinaryOp.Equal, Float(Sat(Add(R(_i), F64(3)))), next)));
    yield return Case("another index converted", Bin(IrBinaryOp.LogicalAnd, test.Left, Bin(IrBinaryOp.Equal, Float(Sat(next)), Add(R(_i), F64(3)))));
    yield return Case("a number that is no length", Test(R(_n), next));
    yield return Case("or", Bin(IrBinaryOp.LogicalOr, test.Left, test.Right));
  }

  [TestCaseSource(nameof(OtherTests))]
  public void AnotherTest_StaysAsItIs(IrExpr condition) {
    var module = Module([.. Array, new IrDeclare(_i, F64(0)), For(Less(R(_i), Float(R(_n))), Step(_i, 2), Mix(new IrConditional(condition, I(1), I(2))))]);
    Assert.That(Counter(module, 0, 1, 5, 9), Is.EqualTo(IrType.I64));
    Assert.That(IrTree.Nodes(IrTree.Nodes(Lowered(module).Body).OfType<IrConditional>().Single().Condition).OfType<IrConvert>().Any(node => node.Contract == IrConversion.Saturate), Is.True);
  }

  /// <summary>What a condition says of a variable holds in the branch it chooses, up to the write of the variable.</summary>
  [Test]
  public void ABranch_KnowsItsCondition() {
    var below = Less(R(_i), F64(4));
    IrExpr Of(params IrStmt[] body) {
      var module = Module([.. Array, new IrDeclare(_i, F64(0)), For(Less(R(_i), Float(R(_n))), Step(_i, 2), body)]);
      Assert.That(Counter(module, 0, 1, 5, 9), Is.EqualTo(IrType.I64));
      return IrTree.Nodes(Lowered(module).Body).OfType<IrBinary>().Last(node => node.Op == IrBinaryOp.LessOrEqual || node.Op == IrBinaryOp.Multiply) is { Op: IrBinaryOp.LessOrEqual } kept ? kept : C(IrType.Bool, 1);
    }

    // i <= 3 is decided where i < 4 holds.
    IrStmt asked = new IrIf(Bin(IrBinaryOp.LessOrEqual, R(_i), F64(3)), Block(new IrAssign(_s, Add(R(_s), I(1)))), null);
    IrConst one = C(IrType.Bool, 1);
    Assert.Multiple(() => {
      Assert.That(Of(Mix(I(1)), new IrIf(below, Block(asked), null)), Is.EqualTo(one), "then");
      Assert.That(Of(Mix(I(1)), new IrIf(Bin(IrBinaryOp.LogicalAnd, Less(R(_s), I(1 << 20)), below), Block(asked), null)), Is.EqualTo(one), "a part of the condition");
      Assert.That(Of(Mix(I(1)), new IrIf(below, Block(new IrIf(Less(R(_s), I(9)), Block(asked), null)), null)), Is.EqualTo(one), "an if in it");
      Assert.That(Of(Mix(I(1)), new IrIf(below, Block(new IrWhile(Less(R(_s), I(9)), Block(asked, new IrAssign(_s, Add(R(_s), I(5)))))), null)), Is.EqualTo(one), "a loop in it");
      Assert.That(Of(Mix(I(1)), new IrIf(below, Block(), Block(asked))), Is.Not.EqualTo(one), "else");
      Assert.That(Of(Mix(I(1)), new IrIf(below, Block(new IrExprStmt(I(0))), null), asked), Is.Not.EqualTo(one), "behind it");
      Assert.That(Of(Mix(I(1)), new IrIf(Bin(IrBinaryOp.LogicalOr, below, Less(R(_s), I(9))), Block(asked), null)), Is.Not.EqualTo(one), "one of two");
    });
  }

  /// <summary>A bound ends where its variable is written: <c>j</c> is 1 to 9 at the read, tested to be below 4 first.</summary>
  private static IEnumerable<TestCaseData> Writes() {
    TestCaseData Case(string name, IrType type, params IrStmt[] branch) => new TestCaseData(type, branch).SetName($"AWrite_EndsTheBound({name})");
    var set = new IrAssign(_j, F64(9));
    // Decided where j < 4 still held: 9 is above 3.
    IrExpr asked = new IrConditional(Bin(IrBinaryOp.LessOrEqual, R(_j), F64(3)), Read(R(_j)), I(5));
    var read = Mix(asked);
    var first = Less(R(_s), I(1 << 28));
    IrExpr Value(IrExpr result) => new IrBlockValue(Block(set), result);
    yield return Case("none", IrType.I32, read);
    yield return Case("in front", IrType.I32, set, read);
    yield return Case("in a branch", IrType.I32, new IrIf(first, Block(set), null), read);
    yield return Case("two blocks further in", IrType.I32, Block(new IrIf(first, Block(Block(set)), null)), read);
    yield return Case("in a loop in front", IrType.I32, new IrWhile(Less(R(_j), F64(4)), Block(set)), read);
    yield return Case("later in a loop", IrType.I32, new IrDeclare(L("k", IrType.I32), I(0)), new IrWhile(Less(R(L("k", IrType.I32)), I(3)), Block(read, set, new IrAssign(L("k", IrType.I32), Add(R(L("k", IrType.I32)), I(1))))));
    yield return Case("in a try", IrType.I32, new IrTry(Block(set, new IrIf(Bin(IrBinaryOp.GreaterOrEqual, R(_n), I(0)), Block(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrStrConst("no")]))), null)), [new IrCatch(IrExceptionClass.Exception, null, null, Block(read))], null));
    yield return Case("in the condition", IrType.I32, new IrIf(Value(first), Block(read), null));
    yield return Case("in an operand", IrType.I32, Mix(Add(Value(I(1)), asked)));
    yield return Case("in the choice", IrType.I32, Mix(new IrConditional(Value(first), asked, I(3))));
    yield return Case("by a step", IrType.I32, Mix(Add(Add(Index(new IrStep(R(_j), true, false, false)), Index(new IrStep(R(_j), true, false, false))), asked)));
  }

  [TestCaseSource(nameof(Writes))]
  public void AWrite_EndsTheBound(IrType type, IrStmt[] branch) {
    IrExpr below = Less(R(_j), F64(4));
    var module = Module([.. Array, new IrDeclare(_i, F64(0)), For(Less(R(_i), F64(1)), Step(_i, 1), new IrDeclare(_j, F64(1)), new IrIf(below, Block(Step(_j, 1)), null), new IrIf(below, Block(branch), null))]);
    Assert.That(Counter(module, 0, 3), Is.EqualTo(IrType.I32));
    Assert.That(Lowered(module).Locals.Single(local => local.Name == "j").Type, Is.EqualTo(type));
  }

  /// <summary>Tests, reads and writes under conditions drawn at random give what they gave.</summary>
  [Test]
  public void RandomBranches_GiveWhatTheyGave() {
    var random = new Random(3142);
    IrBinaryOp[] orders = [IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual];
    IrLocal[] counters = [_i, _j];
    IrExpr Position() => random.Next(5) switch {
      0 => R(counters[random.Next(2)]),
      1 => Add(R(counters[random.Next(2)]), F64(random.Next(-3, 4))),
      2 => Bin(IrBinaryOp.Subtract, R(counters[random.Next(2)]), F64(random.Next(-3, 4))),
      3 => Add(F64(random.Next(-3, 4)), R(counters[random.Next(2)])),
      _ => Add(R(_i), Bin(IrBinaryOp.Multiply, R(_j), F64(random.Next(3))))
    };
    IrExpr Asked() => random.Next(5) switch {
      0 => Test(new IrArrayLength(R(_a)), Position()),
      1 => Bin(IrBinaryOp.LogicalAnd, Asked(), Asked()),
      2 => new IrBlockValue(Block(Write()), Less(Position(), F64(random.Next(6)))),
      _ => Bin(orders[random.Next(4)], Position(), F64(random.Next(-2, 7)))
    };
    IrAssign Write() => new(counters[random.Next(2)], F64(random.Next(-2, 9)));
    // A bound, a write of its variable somewhere inside, and a comparison the bound would decide.
    IrIf Bounded(IrLocal counter) {
      IrExpr Compared() => Bin(orders[random.Next(4)], R(counter), F64(random.Next(-2, 9)));
      var write = new IrAssign(counter, F64(random.Next(-2, 9)));
      IrStmt inside = random.Next(6) switch {
        0 => write,
        1 => Block(Block(write)),
        2 => new IrIf(Asked(), Block(write), null),
        3 => new IrIf(Asked(), Block(), Block(write)),
        4 => new IrTry(Block(write), [new IrCatch(IrExceptionClass.Exception, null, null, Block())], null),
        _ => Mix(new IrBlockValue(Block(write), I(1)))
      };
      return new IrIf(Compared(), Block(inside, Mix(new IrConditional(Compared(), I(1), I(2)))), null);
    }

    IrStmt Statement(int depth) => random.Next(depth > 0 ? 8 : 4) switch {
      0 => Mix(Read(Position())),
      1 => Mix(Add(Read(Position()), Read(Position()))),
      2 => random.Next(3) > 0 ? Write() : Mix(Index(Position())),
      3 => Mix(new IrConditional(Asked(), I(1), I(2))),
      4 => new IrIf(Asked(), Some(depth - 1), random.Next(2) == 0 ? Some(depth - 1) : null),
      7 => Bounded(counters[random.Next(2)]),
      5 => Mix(new IrConditional(Asked(), Read(Position()), new IrBlockValue(Block(Write()), Read(Position())))),
      _ => new IrTry(Some(depth - 1), [new IrCatch(IrExceptionClass.Exception, null, null, Some(depth - 1))], null)
    };
    IrBlock Some(int depth) => new([.. Enumerable.Range(0, random.Next(2, 6)).Select(_ => Statement(depth))]);

    var integers = 0;
    for (var number = 0; number < 200; ++number) {
      // The passes are counted apart, so that every module ends whatever the counters are set to.
      var passes = L("p", IrType.I32);
      var pass = new IrAssign(passes, Add(R(passes), I(1)));
      var stop = new IrIf(Bin(IrBinaryOp.Greater, R(passes), I(60)), Block(new IrReturn(R(_s))), null);
      var inner = new IrBlock([pass, stop, .. Some(2).Statements, new IrIf(Less(R(_j), F64(20)), Block(Step(_j, random.Next(1, 3))), null)]);
      var module = Module([.. Array, new IrDeclare(passes, I(0)), new IrDeclare(_i, F64(random.Next(-3, 3))), new IrDeclare(_j, F64(random.Next(3))),
        new IrFor(Less(R(_i), Float(R(_n))), new IrBlock([.. Some(1).Statements, new IrFor(Less(R(_j), F64(random.Next(9))), inner, Block()), pass, stop, new IrIf(Less(R(_i), F64(20)), Block(Step(_i, random.Next(1, 4))), null)]), Block())]);
      var lowered = CppWholeNumbers.Run(module);
      Assert.That(IrVerifier.Verify(lowered), Is.Empty);
      foreach (var argument in new[] { -1, 0, 1, 4, 7 })
        Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"module {number}, f({argument})");

      integers += lowered.Functions[0].Locals.Count(local => local.Name is "i" or "j" && local.Type.IsInteger);
    }

    Assert.That(integers, Is.GreaterThan(300), "of 400 counters");
  }

}
