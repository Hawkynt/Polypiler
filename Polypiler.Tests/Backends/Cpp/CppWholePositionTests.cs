using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Positions that are <c>f64</c> in the IR and integers in C++: stepped more than once under their condition or inside an
/// expression, read through a copy, begun at a constant of the module, or a remainder (#3883). Every module
/// is run by the interpreter before and after. The C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWholePositionTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.F64);
  private static readonly IrLocal _j = L("j", IrType.F64);
  private static readonly IrLocal _k = L("k", IrType.I32);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrBinary Mod(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Remainder, left, right);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrAssign Step(IrLocal local, double by) => new(local, Add(R(local), F64(by)));

  private static IrStep Next(bool up = true, bool postfix = true) => new(R(_i), up, postfix, false);

  /// <summary><c>s = s * 3 + value</c>, which tells the order and the values of the passes.</summary>
  private static IrAssign Sum(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), Index(value)));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_n, _x], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))])]);

  /// <summary><c>i</c> from a value, a <c>while</c> around a body, and what it holds behind it.</summary>
  private static IrModule While(double first, IrExpr condition, params IrStmt[] body)
    => Module(new IrDeclare(_i, F64(first)), new IrWhile(condition, Block(body)), Sum(R(_i)));

  /// <summary>A body run <paramref name="times"/> times.</summary>
  private static IrBlock Times(IrExpr times, params IrStmt[] body)
    => Block(new IrDeclare(_k, I(0)), new IrFor(Less(R(_k), times), Block(body), Block(new IrAssign(_k, Add(R(_k), I(1))))));

  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument), IrValue.Of(2.5)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The first function afterwards, the module well typed and its results those of before.</summary>
  private static IrFunction Lowered(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = CppWholeNumbers.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var argument in new[] { -5, -1, 0, 1, 2, 7 })
      Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");
    return lowered.Functions[0];
  }

  private static string TypeOf(IrModule module, string name = "i") => Lowered(module).Locals.Single(local => local.Name == name).Type.ToString();

  // ---- Steps ------------------------------------------------------------------------------------

  /// <summary>What a condition says holds behind a step as well, moved by it.</summary>
  [Test]
  public void StepsUnderOneCondition_StayBounded() => Assert.Multiple(() => {
    var low = Bin(IrBinaryOp.GreaterOrEqual, R(_i), F64(0));
    Assert.That(TypeOf(While(0, Bin(IrBinaryOp.LessOrEqual, R(_i), F64(7)), Sum(R(_i)), Step(_i, 1), Sum(R(_i)), Step(_i, 1))), Is.EqualTo("i32"), "twice, as statements");
    Assert.That(TypeOf(While(0, Bin(IrBinaryOp.LessOrEqual, R(_i), F64(7)), Sum(Next()), Sum(Add(Next(), Next(postfix: false))))), Is.EqualTo("i32"), "inside expressions");
    Assert.That(TypeOf(While(7, low, Sum(Next(false)), Sum(Next(false, false)))), Is.EqualTo("i32"), "down");
    Assert.That(TypeOf(While(7, low, new IrExprStmt(Next(false)), new IrAssign(_i, Bin(IrBinaryOp.Subtract, R(_i), F64(2))))), Is.EqualTo("i32"), "i--, i -= 2");
    Assert.That(TypeOf(While(0, Less(R(_i), F64(9)), Sum(Next()), new IrIf(Less(R(_s), I(40)), Block(Sum(Next())), Block(Step(_i, 3))))), Is.EqualTo("i32"), "in a branch");
    Assert.That(TypeOf(While(0, Less(R(_i), F64(9)), new IrIf(Less(Next(), F64(4)), Block(Sum(R(_i))), Block(Sum(Next()))))), Is.EqualTo("i32"), "in the condition of a branch");
  });

  /// <summary>The bound moves by what the steps of a statement add, not by more.</summary>
  [TestCase(int.MaxValue - 1.0, "i32")]
  [TestCase((double)int.MaxValue, "i64")]
  public void TwoSteps_EndTwoPastTheBound(double bound, string type) => Assert.Multiple(() => {
    Assert.That(TypeOf(While(int.MaxValue - 9.0, Less(R(_i), F64(bound)), Step(_i, 1), Step(_i, 1))), Is.EqualTo(type), "statements");
    Assert.That(TypeOf(While(int.MaxValue - 9.0, Less(R(_i), F64(bound)), Sum(Add(Next(), Bin(IrBinaryOp.Multiply, Next(), F64(-1)))))), Is.EqualTo(type), "expressions");
    Assert.That(TypeOf(While(-(int.MaxValue - 9.0), Bin(IrBinaryOp.Greater, R(_i), F64(-bound - 1)), Sum(Add(Next(false), Bin(IrBinaryOp.Multiply, Next(false), F64(-1)))))), Is.EqualTo(type), "down");
  });

  /// <summary><c>a[i++]++</c> steps the index in the target of another step: past the bound by one, and by two behind the next.</summary>
  [TestCase(int.MaxValue - 1.0, "i32")]
  [TestCase((double)int.MaxValue, "i64")]
  public void AStepInTheTargetOfAStep_CountsAsWell(double bound, string type) {
    IrStmt Count() => new IrExprStmt(new IrStep(new IrArrayLoad(R(_a), new IrConvert(IrType.I32, Mod(Next(), F64(4)), IrConversion.Trap)), true, true, false));
    var module = Module([.. _primes, new IrDeclare(_i, F64(int.MaxValue - 9.0)), new IrWhile(Less(R(_i), F64(bound)), Block(Count(), Count())), Sum(R(_i)), new IrAssign(_s, Add(R(_s), new IrArrayLoad(R(_a), I(1))))]);
    Assert.That(TypeOf(module), Is.EqualTo(type));
  }

  /// <summary>What a write by no constant step, an inner loop or a block value leaves of a condition: nothing.</summary>
  [Test]
  public void OtherWrites_EndWhatHolds() => Assert.Multiple(() => {
    var few = Less(R(_i), F64(9));
    Assert.That(TypeOf(While(0, few, Sum(R(_i)), new IrAssign(_i, Add(R(_i), R(_x))), Sum(Next()))), Is.EqualTo("f64"), "a step of any width");
    Assert.That(TypeOf(While(0, few, new IrWhile(Less(Bin(IrBinaryOp.Multiply, Next(), F64(0.5)), R(_x)), Block(Sum(Next()))))), Is.EqualTo("f64"), "an inner loop that nothing ends by i");
    var value = new IrBlockValue(Block(new IrWhile(Less(R(_s), I(50)), Block(Sum(Next()), new IrAssign(_s, Add(R(_s), I(1)))))), I(1));
    Assert.That(TypeOf(While(0, few, new IrAssign(_s, Add(value, R(_s))), Step(_i, 1))), Is.EqualTo("f64"), "a loop in a value");
  });

  /// <summary>Behind <c>&amp;&amp;</c> and <c>?:</c> a test says nothing of a variable stepped on the way.</summary>
  [Test]
  public void ATestBesideAStep_KeepsItsResults() {
    var tested = Bin(IrBinaryOp.LogicalAnd, Less(Next(), F64(6)), Bin(IrBinaryOp.Greater, R(_i), F64(-3)));
    var chosen = new IrConditional(Less(R(_i), F64(4)), Add(Next(), R(_i)), R(_i));
    Assert.That(TypeOf(While(0, Less(R(_i), F64(12)), new IrIf(tested, Block(Sum(R(_i))), null), Sum(chosen), Step(_i, 1))), Is.EqualTo("i32"));
  }

  // ---- Copies -----------------------------------------------------------------------------------

  [Test]
  public void ACopyOfAPosition_IsAnInteger() => Assert.Multiple(() => {
    var module = Module(new IrDeclare(_i, F64(0)), Times(Bin(IrBinaryOp.And, R(_n), I(7)), new IrDeclare(_j, R(_i)), Step(_i, 1), Sum(R(_j))));
    Assert.That((TypeOf(module), TypeOf(module, "j")), Is.EqualTo(("i32", "i32")));
    var inside = Module(new IrDeclare(_i, F64(0)), Times(Bin(IrBinaryOp.And, R(_n), I(7)), new IrDeclare(_j, Add(Next(), F64(3))), Sum(Bin(IrBinaryOp.Multiply, R(_j), F64(2)))));
    Assert.That((TypeOf(inside), TypeOf(inside, "j")), Is.EqualTo(("i32", "i32")), "the mask bounds the passes");
    var half = Module(new IrDeclare(_i, F64(0)), Times(I(4), new IrDeclare(_j, Bin(IrBinaryOp.Multiply, R(_i), F64(0.5))), Step(_i, 2), Sum(R(_j))));
    Assert.That((TypeOf(half), TypeOf(half, "j")), Is.EqualTo(("f64", "f64")), "half of it is no copy");
  });

  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));

  private static readonly IrStmt[] _primes = [new IrDeclare(_a, new IrNewArray(_a.Type, I(4))), .. new[] { 3, 5, 7, 11 }.Select((prime, index) => new IrStore(R(_a), I(index), I(prime)))];

  /// <summary><c>a[j = index]</c> as the JavaScript frontend reads what may be outside: the element, or 0.</summary>
  private static IrConditional Read(IrExpr index, IrExpr? length = null) {
    static IrConvert Cut(IrExpr value) => new(IrType.I32, value, IrConversion.Saturate);
    var inside = Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, length ?? new IrArrayLength(R(_a))), new IrConvert(IrType.U32, Cut(new IrBind(_j, index)))), Bin(IrBinaryOp.Equal, Float(Cut(R(_j))), R(_j)));
    return new IrConditional(inside, new IrArrayLoad(R(_a), Cut(R(_j))), I(0));
  }

  private static IrModule Reads(double first, IrExpr index, IrExpr? length = null)
    => Module([.. _primes, new IrDeclare(_j, null), new IrDeclare(_i, F64(first)), Times(I(9), new IrAssign(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), Read(index, length)))), Sum(R(_i))]);

  /// <summary>The index of a read is written to a variable in the test of it: an integer as well, tested with one comparison, or two where it may be below 0.</summary>
  [Test]
  public void ACopyMadeInTheTestOfAnIndex_IsAnInteger() {
    string Of(double first, IrExpr index, IrExpr? length = null) {
      var module = Reads(first, index, length);
      var test = IrTree.Nodes(Lowered(module).Body).OfType<IrConditional>().Single().Condition;
      return $"{TypeOf(module, "j")} {string.Join(" ", IrTree.Nodes(test).OfType<IrBinary>().Select(node => node.Op))}";
    }

    Assert.Multiple(() => {
      Assert.That(Of(0, Next()), Is.EqualTo("i32 Greater"));
      Assert.That(Of(0, Bin(IrBinaryOp.Subtract, Next(), F64(3))), Is.EqualTo("i32 LogicalAnd Greater Subtract GreaterOrEqual"));
      Assert.That(Of(int.MaxValue - 4.0, Next()), Is.EqualTo("i64 Greater"), "past the largest");
      Assert.That(Of(0, Mod(Next(), F64(4))), Is.EqualTo("i32 Greater Remainder"));
      Assert.That(Of(0, Bin(IrBinaryOp.Multiply, Next(), F64(0.5))), Does.StartWith("f64 LogicalAnd Greater"), "a fraction");
      Assert.That(Of(0, Bin(IrBinaryOp.Multiply, Next(), F64(-1))), Is.EqualTo("i32 LogicalAnd Greater Multiply GreaterOrEqual"), "no index tells -0 from 0");
      // The length is asked first: a count of its own is no less than what it was.
      Assert.That(Of(0, Next(), Bin(IrBinaryOp.And, Index(R(_i)), I(3))), Does.StartWith("f64").Or.StartWith("i32"), "a length that reads the position");
    });
    var other = Reads(0, Next());
    var integer = L("whole", IrType.I32);
    Assert.That(TypeOf(Module(new IrDeclare(integer, null), new IrDeclare(_i, F64(0)), Times(I(3), Sum(Float(new IrBind(integer, Index(Next()))))))), Is.EqualTo("i32"), "a bound integer stays as it is");
    Assert.That(Lowered(other).Locals.All(local => !local.Type.IsFloat || local.Name == "x"), Is.True);
  }

  // ---- Constants of the module ------------------------------------------------------------------

  private static readonly IrGlobal _six = new("SIX", IrType.F64, Add(F64(5), F64(1)));

  private static IrModule From(IrExpr first, IrExpr bound, params IrGlobal[] globals)
    => Module(new IrDeclare(_i, first), new IrFor(Less(R(_i), bound), Block(Sum(R(_i))), Block(Step(_i, 1)))) with { Globals = globals };

  [Test]
  public void AConstantOfTheModule_IsItsNumber() => Assert.Multiple(() => {
    static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);
    var number = new IrModuleConst("K", IrType.F64, [Bits(12)]);
    var whole = new IrModuleConst("W", IrType.I32, [12]);
    var twelve = new IrGlobal("TWELVE", IrType.I32, I(12));
    var next = new IrGlobal("NEXT", IrType.F64, Add(new IrGlobalRef(_six), new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [F64(4.5)])));
    var cut = new IrGlobal("CUT", IrType.F64, new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [Bin(IrBinaryOp.Divide, F64(25), F64(2))]));
    Assert.That(TypeOf(From(F64(0), new IrConstRef(number)) with { Constants = [number] }), Is.EqualTo("i32"));
    Assert.That(TypeOf(From(F64(0), Float(new IrConstRef(whole))) with { Constants = [whole] }), Is.EqualTo("i32"));
    Assert.That(TypeOf(From(new IrGlobalRef(_six), Float(new IrGlobalRef(twelve)), _six, twelve)), Is.EqualTo("i32"));
    Assert.That(TypeOf(From(new IrGlobalRef(_six), new IrGlobalRef(next), _six, next)), Is.EqualTo("i32"));
    Assert.That(TypeOf(From(Mod(new IrGlobalRef(_six), F64(4)), new IrGlobalRef(cut), _six, cut)), Is.EqualTo("i32"));
    Assert.That(TypeOf(From(new IrGlobalRef(_six), Bin(IrBinaryOp.Divide, Float(new IrConstRef(whole)), F64(1.5)), _six) with { Constants = [whole] }), Is.EqualTo("i32"), "12 / 1.5");
    Assert.That(TypeOf(From(Bin(IrBinaryOp.Subtract, new IrGlobalRef(_six), F64(2)), Bin(IrBinaryOp.Multiply, new IrGlobalRef(_six), F64(1.5)), _six)), Is.EqualTo("i32"), "6 - 2 to 6 * 1.5");
    // Without the range of an i32 the last step could pass it.
    Assert.That(TypeOf(From(F64(0), Bin(IrBinaryOp.Add, Float(new IrConstRef(whole)), F64(3))) with { Constants = [whole] }), Is.EqualTo("i32"));
  });

  /// <summary>A loop of an integer up to a constant of the module makes so many passes: the position ends at the largest <c>i32</c>, or one behind it.</summary>
  [TestCase(12, "i32")]
  [TestCase(13, "i64")]
  public void AConstantOfTheModule_SaysHowOftenALoopRuns(int passes, string type) {
    var constant = new IrModuleConst("W", IrType.I32, [passes]);
    var global = new IrGlobal("PASSES", IrType.I32, I(passes));
    IrModule Of(IrExpr bound) => Module(new IrDeclare(_i, F64(int.MaxValue - 12.0)), Times(bound, Sum(Next())));
    Assert.Multiple(() => {
      Assert.That(TypeOf(Of(new IrConstRef(constant)) with { Constants = [constant] }), Is.EqualTo(type));
      Assert.That(TypeOf(Of(new IrGlobalRef(global)) with { Globals = [global] }), Is.EqualTo(type));
    });
  }

  /// <summary>A global something writes, or nothing gives a number, may hold anything.</summary>
  [Test]
  public void AGlobalThatMayChange_IsNoNumber() => Assert.Multiple(() => {
    string Of(IrGlobal global, params IrStmt[] writes) => TypeOf(Module([new IrIf(Less(R(_n), I(-9)), Block(writes), null), new IrDeclare(_i, new IrGlobalRef(global)), new IrFor(Less(R(_i), F64(9)), Block(Sum(R(_i))), Block(Step(_i, 1)))]) with { Globals = [global] });
    var read = new IrGlobalRef(_six);
    Assert.That(Of(_six), Is.EqualTo("i32"));
    Assert.That(Of(_six, new IrGlobalAssign(_six, R(_x))), Is.EqualTo("f64"), "assigned");
    Assert.That(Of(_six, new IrExprStmt(new IrStep(read, true, true, false))), Is.EqualTo("f64"), "stepped");
    var closure = new IrLambda(IrType.Function(new IrFunctionType([], IrType.I32)), [], [], [], Block(new IrGlobalAssign(_six, F64(0.5)), new IrReturn(I(1))));
    Assert.That(Of(_six, new IrExprStmt(new IrInvoke(IrType.I32, closure, []))), Is.EqualTo("f64"), "in a closure");
    Assert.That(Of(new IrGlobal("UNSET", IrType.F64, null)), Is.EqualTo("f64"), "no initializer");
    var root = new IrIntrinsic(IrIntrinsicOp.Sqrt, IrType.F64, [F64(4)]);
    Assert.That(Of(new IrGlobal("ROOT", IrType.F64, root)), Is.EqualTo("f64"), "not computed here");
    Assert.That(Of(new IrGlobal("FLOOR", IrType.F64, new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [root]))), Is.EqualTo("f64"), "nor its floor");
    Assert.That(Of(new IrGlobal("TRUNC", IrType.F64, new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [root]))), Is.EqualTo("f64"), "nor what is cut off");
    Assert.That(Of(new IrGlobal("LEAST", IrType.F64, Bin(IrBinaryOp.Add, F64(1), root))), Is.EqualTo("f64"), "nor a sum of it");
    Assert.That(Of(new IrGlobal("HALF", IrType.F64, F64(0.5))), Is.EqualTo("f64"), "a fraction");
    Assert.That(Of(new IrGlobal("ZERO", IrType.F64, F64(-0.0))), Is.EqualTo("i32"), "-0, which nothing tells from 0");
  });

  /// <summary>A static field a caller of the package may write is no number; one of the class alone is.</summary>
  [TestCase(IrVisibility.Public, IrGlobalMutability.Mutable, "f64")]
  [TestCase(IrVisibility.Public, IrGlobalMutability.ReadOnly, "i32")]
  [TestCase(IrVisibility.Private, IrGlobalMutability.Mutable, "i32")]
  public void AStaticField_IsANumberWhereNobodyElseWritesIt(IrVisibility visibility, IrGlobalMutability mutability, string expected) {
    var field = _six with { Visibility = visibility, Mutability = mutability };
    var type = new IrClassType("C") { IsSealed = true };
    type.Define([]);
    type.Inherit(null, []);
    type.DefineMembers([], [], [], [field]);
    Assert.That(TypeOf(From(new IrGlobalRef(field), F64(9), field) with { Types = [type] }), Is.EqualTo(expected));
  }

  /// <summary>An index made of constants alone is one: <c>a[SIX + 2]</c> is <c>a[8]</c>.</summary>
  [Test]
  public void AConversionOfConstants_IsTheirNumber() => Assert.Multiple(() => {
    static string Of(IrExpr tree, IrConversion contract = IrConversion.Trap)
      => string.Join(" ", IrTree.Nodes(Lowered(Module(new IrAssign(_s, new IrConvert(IrType.I32, tree, contract))) with { Globals = [_six] }).Body.Statements[1]).Select(node => node switch { IrConst constant => $"{constant.Value}", IrConvert conversion => $"{conversion.Contract}", _ => node.GetType().Name }));
    var six = new IrGlobalRef(_six);
    Assert.That(Of(Add(six, F64(2))), Is.EqualTo("8"));
    Assert.That(Of(six, IrConversion.Saturate), Is.EqualTo("6"));
    Assert.That(Of(Bin(IrBinaryOp.Multiply, six, F64(1e9))), Is.EqualTo("Trap 6000000000"), "still traps");
    Assert.That(Of(Bin(IrBinaryOp.Multiply, six, F64(1e9)), IrConversion.Saturate), Does.StartWith("Saturate IrBinary"), "still saturates");
    Assert.That(Of(Bin(IrBinaryOp.Multiply, six, F64(0.25))), Does.StartWith("Trap IrBinary"), "a fraction");
    Assert.That(Of(Bin(IrBinaryOp.Divide, six, F64(0))), Does.StartWith("Trap IrBinary"), "infinite");
    Assert.That(Of(Bin(IrBinaryOp.Multiply, six, F64(1e300))), Does.StartWith("Trap IrBinary"), "past 2^53");
    var wrapped = Lowered(Module(new IrAssign(_s, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [Bin(IrBinaryOp.Multiply, six, F64(1e9))]))) with { Globals = [_six] });
    Assert.That(IrTree.Nodes(wrapped.Body).Any(node => node is IrIntrinsic), Is.False, "ToInt32 is a wrap");
  });

  // ---- Remainders -------------------------------------------------------------------------------

  private static IrModule Remainders(IrExpr first, IrExpr next, IrExpr read) => Module(new IrDeclare(_i, first), Times(I(9), Sum(read), new IrAssign(_i, next)));

  [Test]
  public void ARemainderOfWholeNumbers_IsAnInteger() => Assert.Multiple(() => {
    Assert.That(TypeOf(Remainders(F64(0), Add(R(_i), F64(3)), Mod(Add(R(_i), F64(1)), F64(4)))), Is.EqualTo("i32"), "of a position");
    var number = Float(Bin(IrBinaryOp.And, R(_n), I(7)));
    Assert.That(TypeOf(Remainders(F64(0), Mod(Add(R(_i), F64(1)), F64(5)), Float(new IrConditional(Less(R(_i), number), I(1), I(2))))), Is.EqualTo("f64"), "a ring nothing reads as an integer");
    var read = Lowered(Remainders(F64(0), Add(R(_i), F64(3)), Mod(Add(R(_i), F64(1)), F64(4))));
    Assert.That(IrTree.Nodes(read.Body).Any(node => node.Type.IsFloat), Is.False, "no float is left");
  });

  /// <summary>An index that goes round, <c>p = (p + 1) % 5</c>, settles though the sum alone would grow.</summary>
  [Test]
  public void ARing_Settles() {
    var copy = new IrDeclare(_j, F64(0));
    var module = Module(copy, new IrDeclare(_i, F64(0)), new IrFor(Less(R(_j), F64(12)), Block(Sum(Add(R(_i), R(_j)))), Block(Step(_j, 1), new IrAssign(_i, Mod(Add(R(_i), F64(1)), F64(5))))));
    Assert.That((TypeOf(module), TypeOf(module, "j")), Is.EqualTo(("i32", "i32")));
  }

  [TestCase(4.0, true)]
  [TestCase(1.0, true)]
  [TestCase(0.0, false)]
  [TestCase(-4.0, false)]
  [TestCase(2.5, false)]
  [TestCase(double.PositiveInfinity, false)]
  public void TheDivisor_IsAWholeNumberAboveZero(double divisor, bool integer)
    => Assert.That(TypeOf(Remainders(F64(0), Add(R(_i), F64(3)), Mod(R(_i), F64(divisor)))), Is.EqualTo(integer ? "i32" : "f64"));

  /// <summary>A remainder has the sign of its dividend: one that may be negative may be <c>-0</c>, which a variable keeps where something sees it, and no conversion does.</summary>
  [Test]
  public void TheDividend_MayBeNegativeWhereNothingSeesTheZero() => Assert.Multiple(() => {
    var remainder = Mod(R(_i), F64(4));
    Assert.That(TypeOf(Remainders(F64(-9), Add(R(_i), F64(3)), remainder)), Is.EqualTo("i32"), "converted");
    IrModule Kept(double first, IrExpr? sees = null) => Module(new IrDeclare(_i, F64(first)), Times(I(9), new IrDeclare(_j, remainder), Sum(Add(R(_j), R(_i))), Sum(new IrConditional(Less(sees ?? F64(1), F64(0)), F64(1), F64(2))), Step(_i, 1)));
    Assert.That(TypeOf(Kept(-9), "j"), Is.EqualTo("i32"), "a variable nothing sees the zero of (#4331)");
    Assert.That(TypeOf(Kept(-9, Bin(IrBinaryOp.Divide, F64(1), R(_j))), "j"), Is.EqualTo("f64"), "1 / -0 is below 0");
    Assert.That(TypeOf(Kept(0), "j"), Is.EqualTo("i32"));
    var between = Module(new IrDeclare(_i, F64(1)), new IrDeclare(_j, Float(new IrConvert(IrType.U8, R(_n)))), Times(I(3), Sum(Mod(F64(100), Add(R(_i), R(_j)))), Step(_i, 1)));
    Assert.That(TypeOf(between), Is.EqualTo("i32"), "a divisor known by its interval");
    Assert.That(TypeOf(Module(new IrDeclare(_i, F64(0)), Times(I(3), Sum(Mod(F64(100), R(_i))), Step(_i, 1)))), Is.EqualTo("f64"), "one that may be 0");
  });

  // ---- Everything at random ---------------------------------------------------------------------

  /// <summary>Loops that step their variable anywhere, up and down, give what they gave.</summary>
  [Test]
  public void RandomLoops_KeepTheirResults() {
    var random = new Random(3520);
    var integers = 0;
    IrBinaryOp[] comparisons = [IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual];
    for (var number = 0; number < 600; ++number) {
      var up = random.Next(2) == 0;
      IrExpr Leaf() => random.Next(8) switch {
        0 => F64(random.Next(-3, 9)),
        1 => new IrGlobalRef(_six),
        2 or 3 => Next(random.Next(5) == 0 ? !up : up, random.Next(2) == 0),
        4 => R(_j),
        _ => R(_i)
      };
      IrExpr Tree(int depth) => depth == 0 ? Leaf() : random.Next(5) switch {
        0 => Mod(Tree(depth - 1), F64(random.Next(1, 7))),
        1 => Bin(IrBinaryOp.Multiply, Tree(depth - 1), F64(random.Next(-2, 4))),
        2 => new IrConditional(Test(), Tree(depth - 1), Tree(depth - 1)),
        _ => Bin(random.Next(2) == 0 ? IrBinaryOp.Add : IrBinaryOp.Subtract, Tree(depth - 1), Tree(depth - 1))
      };
      IrExpr Test() {
        var test = Bin(comparisons[random.Next(4)], random.Next(4) == 0 ? Next(up) : R(_i), random.Next(4) == 0 ? new IrGlobalRef(_six) : F64(random.Next(-4, 12)));
        return random.Next(4) == 0 ? Bin(IrBinaryOp.LogicalAnd, test, Bin(comparisons[random.Next(4)], Leaf(), F64(random.Next(-4, 12)))) : test;
      }
      IrStmt Statement(int depth) => random.Next(depth > 0 ? 9 : 5) switch {
        8 => new IrExprStmt(new IrStep(new IrArrayLoad(R(_a), new IrConvert(IrType.I32, Mod(Bin(IrBinaryOp.Multiply, Next(up), Next(up)), F64(4)), IrConversion.Saturate)), true, true, false)),
        7 => new IrAssign(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), Read(Tree(1)))),
        0 => Step(_i, up ? random.Next(1, 4) : -random.Next(1, 4)),
        1 => new IrExprStmt(Next(up)),
        2 => new IrAssign(_j, Tree(1)),
        5 => new IrIf(Test(), Body(depth - 1), random.Next(2) == 0 ? Body(depth - 1) : null),
        6 => Block(Sum(R(_i)), new IrWhile(Bin(IrBinaryOp.LogicalAnd, Test(), Less(R(_k), I(60))), Body(depth - 1))),
        _ => Sum(Tree(2))
      };
      // Every pass counts, so that every module ends.
      IrBlock Body(int depth) => Block([new IrAssign(_k, Add(R(_k), I(1))), .. Enumerable.Range(0, random.Next(1, 4)).Select(_ => Statement(depth))]);
      var condition = Bin(IrBinaryOp.LogicalAnd, Less(R(_k), I(60)), Bin(comparisons[(up ? 0 : 2) + random.Next(2)], R(_i), F64(random.Next(3, 9) * (up ? 1 : -1))));
      IrStmt loop = random.Next(2) == 0 ? new IrWhile(condition, Body(2)) : new IrFor(condition, Body(2), Block(random.Next(2) == 0 ? Step(_i, up ? 2 : -2) : new IrExprStmt(Next(up))));
      var module = Module([.. _primes, new IrDeclare(_k, I(0)), new IrDeclare(_j, F64(0)), new IrDeclare(_i, random.Next(3) == 0 ? new IrGlobalRef(_six) : F64(random.Next(-3, 4))), loop, Sum(R(_i)), Sum(R(_j))]) with { Globals = [_six] };
      var lowered = CppWholeNumbers.Run(module);
      Assert.That(IrVerifier.Verify(lowered), Is.Empty, $"module {number}");
      Assert.That(Ran(lowered, 1), Is.EqualTo(Ran(module, 1)), $"module {number}");
      if (lowered.Functions[0].Locals.Single(local => local.Name == "i").Type.IsInteger)
        ++integers;
    }

    Assert.That(integers, Is.GreaterThan(150), "loops with an integer");
  }

  /// <summary>A global whose number took the place of every read of it is not written, since g++ reports it; any other is.</summary>
  [Test]
  public void AGlobalNothingReadsAnyMore_IsNotWritten() => Assert.Multiple(() => {
    var nine = new IrGlobal("nine", IrType.F64, F64(9));
    var start = new IrGlobal("start", IrType.F64, new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [Bin(IrBinaryOp.Divide, new IrGlobalRef(nine), F64(4))]));
    var half = new IrGlobal("half", IrType.F64, F64(0.5));
    IrModule Of(IrExpr read, params IrGlobal[] others) => Module(new IrDeclare(_i, new IrGlobalRef(start)), Times(I(3), Sum(R(_i)), Step(_i, 1)), Sum(read)) with { Globals = [nine, start, .. others] };
    string Names(IrModule module) => string.Join(", ", CppWholeNumbers.Run(module).Globals.Select(global => global.Name));

    Assert.That(Names(Of(F64(1))), Is.Empty, "nor is what only its first value reads");
    Assert.That(Names(Of(new IrGlobalRef(half), half)), Is.EqualTo("half"), "a fraction is read");
    Assert.That(Names(Of(F64(1), half)), Is.EqualTo("half"), "nothing read it before");

    var type = new IrClassType("C") { IsSealed = true };
    type.Define([]);
    type.Inherit(null, []);
    type.DefineMembers([], [], [], [start]);
    Assert.That(Names(Of(F64(1)) with { Types = [type] }), Is.EqualTo("nine, start"), "a static field");
  });

  /// <summary>What only a branch reads and calls that an interval switches off is not written.</summary>
  [Test]
  public void WhatADecidedBranchNames_IsNotWritten() {
    var half = new IrGlobal("half", IrType.F64, F64(0.5));
    IrModule Of(double above) => Module(new IrDeclare(_i, F64(0)), Times(I(3), new IrIf(Less(F64(above), R(_i)), Block(Sum(new IrCall("g", IrType.F64, [R(_n)])), Sum(new IrGlobalRef(half))), null), Sum(R(_i)), Step(_i, 1))) with { Globals = [half] };
    IrModule Legal(double above) {
      var module = Of(above);
      // More than one operator, so that O0006 leaves the call.
      var g = Function("g", IrType.F64, [_n], new IrDeclare(_x, Bin(IrBinaryOp.Multiply, Float(R(_n)), F64(0.5))), new IrReturn(Add(R(_x), R(_x)))) with { IsPublic = false };
      return CppEmitter.Legalize(module with { Functions = [.. module.Functions, g] }, () => throw new InvalidOperationException());
    }

    Assert.Multiple(() => {
      Assert.That((Legal(1).Functions.Count, Legal(1).Globals.Count), Is.EqualTo((2, 1)), "i may be 2");
      Assert.That((Legal(3).Functions.Count, Legal(3).Globals.Count), Is.EqualTo((1, 0)), "i is never above 3");
    });
  }

}
