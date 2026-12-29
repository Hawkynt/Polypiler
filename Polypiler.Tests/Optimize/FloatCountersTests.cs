using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The variables conditions bound are integers (#3593), whatever the target. The oracles are the interpreter on the
/// module before the pass and the values node prints, written out. Converted from the tests of the JVM's pass (#3198).
/// </summary>
[TestFixture]
public sealed class FloatCountersTests {

  private const string Whole = "i32";
  private const string Long = "i64";
  private const string Double = "f64";

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _d = L("d", IrType.F64);
  private static readonly IrLocal _p = L("p", IrType.F64);
  private static readonly IrLocal _q = L("q", IrType.F64);
  private static readonly IrLocal _t = L("t", IrType.I32);

  internal static readonly int[] Arguments = [0, 1, 2, 3, 7, -1, -5, 40];

  private static IrConvert F(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Int(IrExpr value, IrConversion contract = IrConversion.Saturate) => new(IrType.I32, value, contract);

  private static IrBinary Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrIntrinsic Least(IrExpr left, IrExpr right) => new(IrIntrinsicOp.Min, left.Type, [left, right]);

  private static IrIntrinsic Most(IrExpr left, IrExpr right) => new(IrIntrinsicOp.Max, left.Type, [left, right]);

  private static IrAssign Set(IrLocal local, IrExpr value) => new(local, value);

  private static IrAssign Step(IrLocal local, double by) => Set(local, Plus(R(local), F64(by)));

  /// <summary>Folds what a conversion of a variable gives into <c>t</c>.</summary>
  private static IrAssign Take(IrLocal local) => Set(_t, Plus(Bin(IrBinaryOp.Multiply, R(_t), I(31)), Int(R(local))));

  /// <summary><c>int f(int n, double d) { int t = 0; double p = 0; …; return t; }</c>.</summary>
  private static IrModule Module(params IrStmt[] body)
    => new("Counters", [Function("f", IrType.I32, [_n, _d], [new IrDeclare(_t, I(0)), new IrDeclare(_p, F64(0)), .. body, new IrReturn(R(_t))])]);

  private static string TypeOf(IrModule module, string local) {
    var lowered = FloatCounters.Run(module);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    return lowered.Functions.SelectMany(function => function.Locals).First(declared => declared.Name == local).Type.ToString().ToLowerInvariant();
  }

  /// <summary>What a function gives in the interpreter: its result, or the name and the message of what it throws behind a colon.</summary>
  internal static string Called(IrModule module, string function, params object[] arguments) {
    try {
      return Convert.ToString(IrInterpreter.Call(module, function, arguments, 2_000_000), CultureInfo.InvariantCulture)!;
    } catch (Exception thrown) when (thrown is not AssertionException) {
      return thrown.GetType().Name + ": " + thrown.Message;
    }
  }

  /// <summary>Holds a module against itself with its counters made integers.</summary>
  private static void Same(IrModule module) {
    var lowered = FloatCounters.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var n in Arguments)
      Assert.That(Called(lowered, "f", n, n / 2.0), Is.EqualTo(Called(module, "f", n, n / 2.0)), $"n = {n}");
  }

  private static void Holds(string type, IrModule module, string local = "p") {
    Assert.That(TypeOf(module, local), Is.EqualTo(type));
    Same(module);
  }

  private static IrModule Script(string body) {
    var imported = JavaScriptFrontend.Import("Counted.mjs", $"export function f(n, d) {{ n = n | 0; d = +d; {body} }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Counted" };
  }

  /// <summary>Test design 1: what a loop bounds, whichever loop it is and wherever it steps.</summary>
  [TestCase("let t = 0; for (let p = 0; p < 9; p += 2) t = (t * 7 + (T[p] | 0)) | 0; return t;", Whole)]
  [TestCase("let t = 0; for (let p = 8; p >= 0; p -= 2) t = (t * 7 + (T[p] | 0)) | 0; return t;", Whole)]
  [TestCase("let t = 0; for (let p = 1; p < 9; p *= 2) t = (t * 7 + (T[p] | 0)) | 0; return t;", Whole)]
  [TestCase("let t = 0; let p = 0; while (p < T.length && t < 5000) { t = (t * 7 + (T[p] | 0)) | 0; p += 1; t = t ^ 1; } return t;", Whole)]
  [TestCase("let t = 0; let p = 0; do { t = (t * 7 + (T[p] | 0)) | 0; p += 3; } while (p < 9); return t;", Whole)]
  [TestCase("let t = 0; let p = 0; while (p < T.length && t < 5000) t = (t * 7 + (T[p++] | 0)) | 0; return t;", Whole)]
  [TestCase("let t = 0; for (let k = 0; k < 3; k++) { let p = 0; while (p + 2 <= T.length) { t = (t * 7 + (T[p + 1] | 0)) | 0; p += 2; } } return t;", Whole)]
  public void ALoop_BoundsItsPosition(string body, string type) => Holds(type, Script("const T = [3, 1, 4, 1, 5, 9, 2, 6, 5]; " + body));

  /// <summary>Test design 2: the last value of a counter decides its type.</summary>
  [TestCase(1.0, 0, Whole)]
  [TestCase(2.0, 0, Long)]
  [TestCase(2.0, 1, Whole)]
  [TestCase(1048576.0, 0, Long)]
  [TestCase(1048578.0, 0, Long)]
  [TestCase(1048579.0, 0, Long)]
  [TestCase(1099511627776.0, 0, Long)]
  [TestCase(4503599627370496.0, 0, Long)]
  [TestCase(9007199254740992.0, 0, Double)]
  public void TheLastValue_DecidesTheType(double by, int below, string type)
    => Assert.That(TypeOf(Module(new IrWhile(Less(Plus(R(_p), F64(below)), F(R(_n))), Block(Take(_p), Step(_p, by)))), "p"), Is.EqualTo(type));

  /// <summary>Test design 3: from 2^53 on a double skips integers.</summary>
  [Test]
  public void AValueThatReachesTheLimit_StaysADouble() {
    const double limit = 9007199254740992.0;
    Holds(Long, Module(Set(_p, Plus(F(R(_n)), F64(limit - 2147483648.0))), Take(_p)));
    Holds(Double, Module(Set(_p, Plus(F(R(_n)), F64(limit - 2147483647.0))), Take(_p)));
    Holds(Double, Module(Set(_p, F64(limit)), Take(_p)));
    Holds(Double, Module(new IrWhile(Bin(IrBinaryOp.Greater, F(R(_n)), F64(0)), Block(Take(_p), Step(_p, 1), Set(_n, Bin(IrBinaryOp.ShiftRight, R(_n), I(1)))))));
  }

  private static IEnumerable<TestCaseData> Tests() {
    var p = R(_p);
    var bound = F(I(6));
    IrExpr Not(IrExpr condition) => new IrUnary(IrUnaryOp.LogicalNot, condition);
    IrExpr And(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalAnd, left, right);
    IrExpr Or(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalOr, left, right);
    var open = Bin(IrBinaryOp.Less, R(_t), I(100_000));
    yield return new("less", 0.0, 1.0, Less(p, bound), Whole);
    yield return new("less or equal", 0.0, 1.0, Bin(IrBinaryOp.LessOrEqual, p, bound), Whole);
    yield return new("greater", 0.0, -1.0, Bin(IrBinaryOp.Greater, p, F64(-6)), Whole);
    yield return new("greater or equal", 0.0, -1.0, Bin(IrBinaryOp.GreaterOrEqual, p, F64(-6)), Whole);
    yield return new("bound first, greater", 0.0, 1.0, Bin(IrBinaryOp.Greater, bound, p), Whole);
    yield return new("bound first, greater or equal", 0.0, 1.0, Bin(IrBinaryOp.GreaterOrEqual, bound, p), Whole);
    yield return new("bound first, less", 0.0, -1.0, Bin(IrBinaryOp.Less, F64(-6), p), Whole);
    yield return new("bound first, less or equal", 0.0, -1.0, Bin(IrBinaryOp.LessOrEqual, F64(-6), p), Whole);
    yield return new("equal", 0.0, 1.0, Bin(IrBinaryOp.Equal, p, F64(0)), Whole);
    yield return new("not equal", 0.0, 1.0, Bin(IrBinaryOp.NotEqual, p, bound), Double);
    yield return new("sum", 0.0, 1.0, Less(Plus(p, F64(4)), bound), Whole);
    yield return new("sum, constant first", 0.0, 1.0, Less(Plus(F64(4), p), bound), Whole);
    yield return new("difference", 0.0, 1.0, Less(Bin(IrBinaryOp.Subtract, p, F64(4)), bound), Whole);
    yield return new("subtracted", 0.0, 1.0, Bin(IrBinaryOp.Greater, Bin(IrBinaryOp.Subtract, F64(9), p), F64(2)), Whole);
    yield return new("and", 0.0, 1.0, And(open, Less(p, bound)), Whole);
    yield return new("or of two bounds", 0.0, 1.0, Or(Less(p, bound), Less(p, F64(4))), Whole);
    yield return new("or", 0.0, 1.0, And(Or(Less(p, bound), Less(R(_t), I(50))), open), Double);
    yield return new("not", 0.0, 1.0, Not(Bin(IrBinaryOp.GreaterOrEqual, p, bound)), Whole);
    yield return new("not or", 0.0, 1.0, Not(Or(Not(open), Bin(IrBinaryOp.Greater, p, bound))), Whole);
    yield return new("a saturated int", 0.0, 1.0, Less(Int(p), I(6)), Whole);
    yield return new("a trapped int", 0.0, 1.0, Less(Int(p, IrConversion.Trap), I(6)), Whole);
    yield return new("an unsigned int of a saturated one", 0.0, 1.0, Less(new IrConvert(IrType.U32, Int(p)), U(6)), Whole);
    yield return new("a byte", 0.0, 1.0, Less(new IrConvert(IrType.I32, new IrConvert(IrType.U8, Int(p))), I(6)), Double);
    yield return new("a product", 0.0, 1.0, Less(Bin(IrBinaryOp.Multiply, p, F64(2)), bound), Double);
  }

  /// <summary>Test design 4: the conditions that bound a variable, and those that do not.</summary>
  [TestCaseSource(nameof(Tests))]
  public void AComparison_BoundsItsSides(string _, double start, double by, IrExpr condition, string type)
    => Holds(type, Module(Set(_p, F64(start)), new IrWhile(condition, Block(Take(_p), Step(_p, by)))));

  private static IEnumerable<TestCaseData> Values() {
    var other = F(R(_n));
    yield return new("a fraction", F64(0.5), Double);
    yield return new("a negative zero", F64(-0.0), Double);
    yield return new("not a number", F64(double.NaN), Double);
    yield return new("a parameter", R(_d), Double);
    yield return new("a quotient", Bin(IrBinaryOp.Divide, other, F64(2)), Double);
    yield return new("a negation of what may be zero", new IrUnary(IrUnaryOp.Negate, other), Double);
    yield return new("a negation", new IrUnary(IrUnaryOp.Negate, Plus(F(new IrConvert(IrType.U8, R(_n))), F64(1))), Whole);
    yield return new("a product that may be a negative zero", Bin(IrBinaryOp.Multiply, other, F64(-2)), Double);
    yield return new("a product", Bin(IrBinaryOp.Multiply, other, F64(2)), Long);
    yield return new("a remainder of what may be negative", Bin(IrBinaryOp.Remainder, other, F64(3)), Double);
    yield return new("a remainder", Bin(IrBinaryOp.Remainder, F(new IrConvert(IrType.U8, R(_n))), F64(3)), Whole);
    yield return new("a remainder by what may be zero", Bin(IrBinaryOp.Remainder, F64(3), other), Double);
    yield return new("a choice", new IrConditional(Less(R(_n), I(2)), F64(3), other), Whole);
    yield return new("a choice of a fraction", new IrConditional(Less(R(_n), I(2)), F64(0.5), other), Double);
    yield return new("an unsigned int", F(new IrConvert(IrType.U32, R(_n))), Long);
    yield return new("a long", F(new IrConvert(IrType.I64, R(_n))), Whole);
    yield return new("a long of any value", F(Bin(IrBinaryOp.Multiply, new IrConvert(IrType.I64, R(_n)), I64(1L << 40))), Double);
    yield return new("a float", F(new IrConvert(IrType.F32, R(_n))), Double);
  }

  /// <summary>Test design 5: a value that is no bounded whole number keeps its variable a double.</summary>
  [TestCaseSource(nameof(Values))]
  public void AValue_DecidesTheType(string _, IrExpr value, string type) => Holds(type, Module(Set(_p, value), Take(_p)));

  /// <summary>Test design 6: what else writes or sees a variable keeps it a double.</summary>
  [Test]
  public void AVariableOtherCodeSees_StaysADouble() {
    var function = IrType.Function(IrType.F64);
    Holds(Double, Module(new IrExprStmt(new IrInvoke(IrType.F64, new IrLambda(function, [_p], [], [], Block(new IrReturn(R(_p)))), [])), Take(_p)));
  }

  private static IEnumerable<TestCaseData> Surroundings() {
    TestCaseData Case(string name, string type, params IrStmt[] body) => new(name, type, Module([.. body, Take(_p)]));
    var x = L("x", IrType.F64);
    var numbers = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.F64), [F64(1), F64(2)]);
    var list = new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.F64), [F64(1), F64(2)]);
    yield return Case("a loop over a sequence", Whole, new IrForEachSequence(x, new IrArraySequence(numbers), Block(Set(_p, F64(3)), Take(x))));
    yield return Case("a step in a loop over a sequence", Double, new IrForEachSequence(x, new IrArraySequence(numbers), Block(Step(_p, 1), Take(x))));
    yield return Case("a loop over a list", Whole, new IrForEachCollection(list, EnumerationMode.Live, x, null, Block(Set(_p, F64(3)), Take(x))));

    var none = new IrNone(IrType.Optional(IrType.I32));
    yield return Case("a fallback that binds", Whole, Set(_t, new IrCoalesce(none, Int(new IrBind(_p, F64(3))))), Take(_p));
    yield return Case("a fallback that binds a fraction", Double, Set(_t, new IrCoalesce(none, Int(new IrBind(_p, F64(0.5))))));
    yield return Case("a block in a value", Whole, Set(_t, new IrBlockValue(Block(Set(_p, F64(4))), Int(R(_p)))));
    yield return Case("a block in a value that writes any", Double, Set(_t, new IrBlockValue(Block(Set(_p, R(_d))), Int(R(_p)))));

    var thrown = new IrThrowExpression(IrType.I32, new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrStrConst("x")]));
    yield return Case("a value or an exception", Whole, Set(_p, F(R(_n))), Set(_t, new IrConditional(Less(R(_p), F64(5)), I(1), thrown)));

    var address = new IrIntrinsic(IrIntrinsicOp.AddressOf, IrType.Pointer(IrType.F64), [R(_p)]);
    yield return Case("an address", Double, new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.PointerStore, IrType.Void, [address, F64(2.5)])));

    var filter = new IrCatch(IrExceptionClass.Exception, null, Less(R(_p), F64(6)), Block(Set(_t, Plus(R(_t), I(1)))));
    yield return Case("a filter", Whole, Set(_p, F(R(_n))), new IrTry(Block(Set(_t, thrown)), [filter], null));
    yield return Case("a loop without a condition", Whole, new IrWhile(new IrConst(IrType.Bool, 1), Block(new IrIf(Less(F64(8), R(_p)), Block(new IrBreak()), null), Step(_p, 3))));
    yield return Case("a branch never taken", Whole, new IrIf(new IrConst(IrType.Bool, 0), Block(new IrDeclare(x, null), Set(_p, R(_d))), null));

    var flag = L("flag", IrType.Bool);
    yield return Case("a flag in the condition", Whole,
      new IrDeclare(flag, Bin(IrBinaryOp.Greater, R(_n), I(2))), new IrWhile(Bin(IrBinaryOp.LogicalAnd, R(flag), Less(R(_p), F64(9))), Block(Step(_p, 2))));

    var whole = Int(R(_p));
    IrStmt Four() => Set(_p, F(Bin(IrBinaryOp.And, R(_n), I(3))));
    foreach (var (name, value) in new (string, IrExpr)[] {
      ("a checked sum", Bin(IrBinaryOp.AddChecked, whole, I(3))), ("a checked difference", Bin(IrBinaryOp.SubtractChecked, whole, I(3))),
      ("a remainder of ints", Bin(IrBinaryOp.Remainder, whole, I(3))), ("a remainder by an unknown int", Bin(IrBinaryOp.Remainder, whole, Bin(IrBinaryOp.Or, R(_n), I(1)))),
      ("a mask on the left", Bin(IrBinaryOp.And, I(6), R(_n))), ("a mask of two unknown ints", Bin(IrBinaryOp.And, R(_n), R(_t))),
      ("a negated int", new IrUnary(IrUnaryOp.Negate, whole)), ("an inverted int", new IrUnary(IrUnaryOp.BitNot, whole))
    })
      yield return Case(name, Whole, Four(), Set(_t, value), Set(_p, F(value)));

    IrExpr Wide(IrExpr value) => new IrConvert(IrType.I64, value);
    var square = Bin(IrBinaryOp.Multiply, Wide(R(_n)), Wide(R(_n)));
    yield return Case("a product no double holds", Double, Set(_p, F(Bin(IrBinaryOp.Multiply, square, square))));
    yield return Case("the largest unsigned long", Double, Set(_p, F(new IrConst(IrType.U64, -1))));
  }

  /// <summary>What stands around the writes and reads of a variable: each kind of statement and value keeps its effects and its values.</summary>
  [TestCaseSource(nameof(Surroundings))]
  public void TheSurroundings_KeepTheirValues(string name, string type, IrModule module) => Holds(type, module);

  /// <summary>A variable passed by reference is written by the callee.</summary>
  [Test]
  public void AVariablePassedByReference_StaysADouble() {
    var place = new IrLocal("place", IrType.F64) { Mode = IrLocalMode.Ref };
    var callee = Function("G", IrType.F64, [place], new IrReturn(new IrRefLoad(place)));
    var module = Module(Set(_p, F64(3)), new IrExprStmt(new IrCall("G", IrType.F64, [new IrRef(R(_p))])), Take(_p));
    Holds(Double, module with { Functions = [.. module.Functions, callee] });
  }

  /// <summary>Test design 6: a value bound inside an expression, as <c>data[p++]</c> arrives, is a write like any other.</summary>
  [Test]
  public void ABoundValue_IsAWrite() {
    Holds(Whole, Module(new IrDeclare(_q, null), Set(_t, Int(Plus(new IrBind(_q, F(R(_n))), R(_q))))), "q");
    Holds(Double, Module(new IrDeclare(_q, null), Set(_t, Int(Plus(new IrBind(_q, R(_d)), R(_q))))), "q");
    Holds(Whole, Module(new IrDeclare(_q, null), Set(_t, Plus(I(1), new IrConditional(Less(new IrBind(_q, F(R(_n))), F64(3)), I(1), I(2))))), "q");
    var number = L("m", IrType.I32);
    Holds(Double, Module(new IrDeclare(number, null), Set(_t, Plus(new IrBind(number, R(_n)), R(number)))));
  }

  /// <summary>Test design 7: the ways out of a loop and the handlers; a value from in front of an exception may be any of those written.</summary>
  [TestCase("let t = 0; for (let p = 0; p < 40; p += 2) { if (p === n * 2) break; if (p % 3 === 1) continue; t = (t * 7 + (p | 0)) | 0; } return t;")]
  [TestCase("let t = 0; for (let p = 0; p < 40; p += 2) { if (p > n) return (p | 0) + t; t = (t + (p | 0)) | 0; } return t;")]
  [TestCase("let t = 0; for (let p = 0; p < 12; p += 2) { switch (p % 3) { case 0: t += 1; break; case 1: t = (t * 3 + (p | 0)) | 0; break; default: t ^= (p | 0); } } return t | 0;")]
  [TestCase("let t = 0; for (let p = 0; p < 12; p += 2) { switch (p % 4) { case 0: t += 1; continue; case 2: t = (t * 3 + (p | 0)) | 0; } t = t ^ 5; } return t | 0;")]
  [TestCase("let t = 0; let p = 0; try { while (p < 20) { if (p > n) throw new Error('x'); p += 3; t = (t + (p | 0)) | 0; } } catch (e) { t = (t * 5 + (p | 0)) | 0; p = 7; } return (t + (p | 0)) | 0;")]
  [TestCase("let t = 0; for (let p = 0; p < 20; p += 2) { try { if (p > n) break; t = (t + (p | 0)) | 0; } finally { t = (t * 3 + (p | 0)) | 0; } } return t;")]
  [TestCase("let t = 0; for (let k = 0; k < 4; k++) for (let p = k; p < 9; p += 3) for (let m = p; m > 0; m -= 2) t = (t * 5 + (m | 0) + (p | 0)) | 0; return t;")]
  public void TheWaysOut_KeepTheirValues(string body) => Holds(Whole, Script(body));

  /// <summary>Test design 7: what a <c>finally</c> writes is unknown behind it.</summary>
  [Test]
  public void AFinallyThatSteps_LeavesNoBound()
    => Holds(Double, Script("let t = 0; for (let p = 0; p < 20; p += 2) { try { if (p > n) continue; t = (t + (p | 0)) | 0; } finally { p += 1; t = (t * 3 + (p | 0)) | 0; } } return t;"));

  /// <summary>Test design 8: the test of an index in front of a read; node prints 1782, 4183 and -619 for 0, 1 and -1.</summary>
  [Test]
  public void TheTestOfAnIndex_ComparesIntegers() {
    var module = Script("const a = [3, 1, 4, 1, 5, 9, 2]; let t = n | 0; for (let p = 0; p < a.length; p += 2) t = (t * 7 + (a[p] | 0) + (a[p + 1] | 0) + (a[p - 1] | 0)) | 0; return t;");
    Holds(Long, module);
    Assert.That(new[] { 0, 1, -1 }.Select(n => Called(FloatCounters.Run(module), "f", n, 0.0)), Is.EqualTo(new[] { "1782", "4183", "-619" }));
    Assert.That(Doubles(FloatCounters.Run(module)), Is.Zero, "a double is left");
  }

  private static int Doubles(IrModule module) => IrTree.Nodes(IntegralFloatNarrowing.Run(module, IrType.I64, null).Functions.Single(function => function.Name == "f").Body)
    .Count(node => node is IrBinary { Left.Type.Kind: IrTypeKind.F64 } or IrConvert { Type.Kind: IrTypeKind.F64 });

  /// <summary>Test design 9: a variable read only as a float gains nothing.</summary>
  [Test]
  public void AVariableReadAsAFloat_StaysADouble() {
    IrStmt[] loop = [new IrDeclare(_q, R(_d)), new IrWhile(Less(R(_p), F64(9)), Block(Set(_q, Plus(R(_q), R(_p))), Step(_p, 2)))];
    var module = Module([.. loop, Set(_t, Int(R(_q)))]);
    Assert.That((TypeOf(module, "p"), TypeOf(module, "q")), Is.EqualTo((Whole, Double)), "q takes p, and an int is made of q");
    module = Module([.. loop, new IrIf(Less(R(_q), F64(0.5)), Block(Set(_t, I(1))), null)]);
    Holds(Double, module);
    Assert.That(FloatCounters.Run(module), Is.SameAs(module));
  }

  /// <summary>Test design 10: beside a variable of its name and the type of the integer, that has a name of its own (#3956).</summary>
  [TestCase("p", "i32", 3.0, "p2", Whole)]
  [TestCase("p2", "i32", 3.0, "p", Whole)]
  [TestCase("p", "i64", 3.0, "p", Whole)]
  [TestCase("p", "i32", 4294967296.0, "p", Long)]
  [TestCase("p", "i32", 0.5, "p", Double)]
  public void ANamesake_KeepsItsName(string taken, string takenType, double value, string name, string type) {
    var namesake = L(taken, takenType == Whole ? IrType.I32 : IrType.I64);
    var module = Module(Set(_p, F64(value)), new IrDeclare(namesake, new IrConst(namesake.Type, 4)), Take(_p), Set(_t, Plus(R(_t), Int(F(R(namesake))))));
    var locals = FloatCounters.Run(module).Functions[0].Locals;
    Assert.That(locals.Select(local => $"{local.Name} {local.Type}".ToLowerInvariant()), Is.EquivalentTo(new[] { "t i32", $"{taken} {takenType}", $"{name} {type}" }));
    Same(module);
  }

  /// <summary>The name of a parameter is taken too, and so is the next one (#3956).</summary>
  [Test]
  public void ANameTakenTwice_IsPassedOver() {
    var (parameter, second) = (L("p", IrType.I32), L("p2", IrType.F64));
    var module = new IrModule("Counters", [Function("f", IrType.I32, [parameter, _d], [
      new IrDeclare(_t, I(0)), new IrDeclare(_p, F64(7)), new IrDeclare(second, R(_d)), Take(_p), new IrReturn(Plus(R(_t), Int(Plus(F(R(parameter)), R(second)))))
    ])]);
    Assert.That(FloatCounters.Run(module).Functions[0].Locals.Select(local => local.Name), Is.EquivalentTo(new[] { "t", "p3", "p2" }));
    Same(module);
  }

  /// <summary>Two loops over one name, of which the frontend makes one a double (#3956).</summary>
  [Test]
  public void TwoLoopsOverOneName_CountIntegers()
    => Assert.That(FloatCounters.Run(Script("let t = 0; const s = new Uint8Array(41); s[9] = 5; let left = Math.min(n, 20); for (let i = 0; i < 16; ++i) t ^= s[i]; for (let i = left + 1; i < 16; ++i) t = (t * 7 + (s[i] | 0)) | 0; return t;")).Functions
      .Single(function => function.Name == "f").Locals.Where(local => local.Name.StartsWith('i')).Select(local => local.Type), Is.All.EqualTo(IrType.I32));

  /// <summary>Test design 11: the pass is a part of O0030 and is switched off with it.</summary>
  [Test]
  public void TheOptions_SwitchItOff() {
    var module = Module(new IrWhile(Less(R(_p), F64(9)), Block(Take(_p), Step(_p, 2))));
    Assert.That(FloatCounters.Run(module), Is.Not.SameAs(module));
    Assert.That(FloatCounters.Run(module, TargetPassOptions.Default), Is.Not.SameAs(module));
    Assert.That(FloatCounters.Run(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0500" } }), Is.Not.SameAs(module));
    Assert.That(FloatCounters.Run(module, TargetPassOptions.None), Is.SameAs(module));
    Assert.That(FloatCounters.Run(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Is.SameAs(module));
    Assert.That(() => FloatCounters.Run(null!), Throws.ArgumentNullException);
  }

  /// <summary>Test design 14: a counter of 64 bits whose condition shows an <c>i32</c> steps in its own type; any other value is widened.</summary>
  [TestCase(IrBinaryOp.Add, -1.0)]
  [TestCase(IrBinaryOp.Subtract, 1.0)]
  public void AStep_IsInTheTypeOfItsCounter(IrBinaryOp op, double by) {
    static IrExpr Written(IrModule module) {
      var last = ((IrWhile)module.Functions[0].Body.Statements.Single(statement => statement is IrWhile)).Body.Statements[^1];
      return ((IrAssign)last).Value;
    }

    IrModule Down(IrExpr value) => Module(
      Set(_p, Bin(IrBinaryOp.Subtract, F(R(_n)), F64(1))),
      new IrWhile(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.GreaterOrEqual, R(_p), F64(0)), Less(R(_t), I(100_000))), Block(Take(_p), Set(_p, value))));

    var stepped = Down(Bin(op, R(_p), F64(by)));
    Holds(Long, stepped);
    Assert.That(Written(FloatCounters.Run(stepped)), Is.EqualTo(Bin(op, R(L("p", IrType.I64)), I64((long)by))));

    var choice = Down(new IrConditional(Less(R(_p), F64(4)), F64(-1), Bin(op, R(_p), F64(by))));
    Holds(Long, choice);
    Assert.That(Written(FloatCounters.Run(choice)), Is.InstanceOf<IrConvert>());
    Holds(Long, Down(Bin(IrBinaryOp.Subtract, F64(-1), R(_p))));
    Holds(Long, Down(Bin(IrBinaryOp.Subtract, R(_p), Plus(F64(1), F64(1)))));
  }

  private static IEnumerable<TestCaseData> Nearest() {
    var other = F(R(_n));
    yield return new("the smaller of two ints", Least(other, F64(5)), Whole);
    yield return new("the larger of two ints", Most(F64(5), other), Whole);
    yield return new("the smaller of three", Least(other, Least(Bin(IrBinaryOp.Subtract, F64(9), other), F64(5))), Whole);
    yield return new("a number cut to a range", Most(F64(0), Least(other, F64(9))), Whole);
    yield return new("the smaller of a long and an int", Least(Plus(other, F64(1)), F64(5)), Whole);
    yield return new("the larger of a long and an int", Most(Plus(other, F64(1)), F64(5)), Long);
    yield return new("a sum of the largest exact ones", Plus(Least(F(new IrConvert(IrType.I64, R(_n))), F64(9007199254740991.0)), F64(1)), Long);
    yield return new("the smaller of a long below every int", Least(Bin(IrBinaryOp.Subtract, other, F64(1)), F64(5)), Long);
    yield return new("two unsigned ints", Least(F(new IrConvert(IrType.U32, R(_n))), F64(4294967295.0)), Long);
    yield return new("a fraction", Least(other, F64(0.5)), Double);
    yield return new("a negative zero", Most(other, F64(-0.0)), Double);
    yield return new("not a number", Least(F64(double.NaN), other), Double);
    yield return new("an infinity", Least(other, F64(double.PositiveInfinity)), Double);
    yield return new("a parameter", Least(R(_d), F64(5)), Double);
    yield return new("a parameter behind", Most(F64(5), R(_d)), Double);
    yield return new("the smaller of two floats", F(Least(new IrConvert(IrType.F32, R(_n)), new IrConvert(IrType.F32, I(5)))), Double);
    yield return new("the smaller int", F(Least(R(_n), I(5))), Whole);
    yield return new("the smaller int of a counter", F(Least(Int(R(_p)), I(5))), Whole);
    yield return new("the larger long", F(Most(new IrConvert(IrType.I64, R(_n)), I64(5))), Whole);
  }

  /// <summary>The smaller and the larger of two whole numbers are whole (#3701); what may be a fraction, -0 or no number stays a double.</summary>
  [TestCaseSource(nameof(Nearest))]
  public void AMinimumAndAMaximum_OfWholeNumbersAreWhole(string _, IrExpr value, string type) => Holds(type, Module(Set(_p, value), Take(_p)));

  /// <summary>A counter below the smaller of two numbers is an integer, and so is the variable that holds the smaller one (#3701).</summary>
  [TestCase("let t = 0; const s = [3, 1, 4, 1, 5, 9, 2]; const limit = Math.min(n, Math.min(s.length - 1, s.length - 2)); let p = 0; while (p < limit) { t = (t * 7 + s[p]) | 0; p += 1; } return t;", "p", Whole)]
  [TestCase("let t = 0; const s = [3, 1, 4, 1, 5, 9, 2]; const limit = Math.min(n, Math.min(s.length - 1, s.length - 2)); let p = 0; while (p < limit) { t = (t * 7 + s[p]) | 0; p += 1; } return t;", "limit", Whole)]
  [TestCase("let t = 0; const s = [3, 1, 4, 1, 5, 9, 2]; for (let p = Math.max(0, n - 3); p < Math.min(s.length, n); p += 1) t = (t * 7 + s[p]) | 0; return t;", "p", Whole)]
  [TestCase("let t = 0; const s = [3, 1, 4, 1, 5, 9, 2]; const limit = Math.min(n, 6.5); let p = 0; while (p < limit) { t = (t * 7 + s[p]) | 0; p += 1; } return t;", "limit", Double)]
  public void ACounterBelowAMinimum_IsAnInteger(string body, string local, string type) => Holds(type, Script(body), local);

  /// <summary>The operands run in their order, each once, and an intermediate one is a write like any other (#3701).</summary>
  [Test]
  public void TheOperandsOfAMinimum_RunOnceInOrder() {
    Holds(Whole, Module(Set(_p, F64(3)), Set(_t, Int(Least(new IrStep(R(_p), true, true, false), new IrStep(R(_p), true, false, false)))), Take(_p)));
    Holds(Double, Module(new IrDeclare(_q, null), Set(_t, Int(Most(new IrBind(_q, R(_d)), R(_q))))), "q");
  }

  private static IEnumerable<TestCaseData> Compared() {
    var p = R(_p);
    IrStmt Flag(IrExpr condition) => new IrIf(condition, Block(Set(_t, Plus(R(_t), I(1)))), null);
    TestCaseData Case(string name, string type, params IrStmt[] body) => new(name, type, Module(body));
    yield return Case("a bound", Whole, Set(_p, Most(F64(0), F(R(_n)))), Flag(Less(p, F(R(_t)))));
    yield return Case("a bound beyond an int", Long, Set(_p, Plus(F(R(_n)), F64(1))), Flag(Less(p, F(R(_t)))));
    yield return Case("a counter and a constant", Whole, new IrWhile(Less(p, F64(9)), Block(Step(_p, 2), Set(_t, Plus(R(_t), I(3))))));
    yield return Case("a counter stepped for its own sake", Whole, new IrWhile(Less(p, F64(9)), Block(new IrExprStmt(new IrStep(p, true, true, false)), Set(_t, Plus(R(_t), I(3))))));
    yield return Case("a sum that is compared", Whole, Set(_p, F(R(_n))), Flag(Less(Plus(p, F64(3)), F(R(_t)))));
    yield return Case("a copy that is compared", Whole, Set(_p, F(R(_n))), new IrDeclare(_q, p), Flag(Less(R(_q), F(R(_t)))));
    yield return Case("compared with a double", Double, Set(_p, F(R(_n))), Flag(Less(p, R(_d))));
    yield return Case("compared with a fraction", Double, Set(_p, F(R(_n))), Flag(Less(p, F64(0.5))));
    yield return Case("compared, and divided", Double, Set(_p, F(R(_n))), Flag(Less(p, F(R(_t)))), Flag(Less(Bin(IrBinaryOp.Divide, F64(1), p), R(_d))));
    yield return Case("a copy that is divided", Double, Set(_p, F(R(_n))), new IrDeclare(_q, p), Flag(Less(p, F(R(_t)))), Flag(Less(Bin(IrBinaryOp.Divide, F64(1), R(_q)), R(_d))));
    yield return Case("a step whose value is a double", Double, new IrDeclare(_q, R(_d)), Set(_q, Plus(R(_q), new IrStep(p, true, false, false))), Flag(Less(R(_q), F64(0.5))));
    yield return Case("a value made of a double", Double, new IrDeclare(_q, R(_d)), Set(_p, Bin(IrBinaryOp.Remainder, F(R(_n)), Plus(F64(3), Bin(IrBinaryOp.Multiply, F64(0), F(Int(R(_q))))))), Flag(Less(p, F(R(_t)))));
    yield return Case("may be a fraction", Double, Set(_p, Bin(IrBinaryOp.Divide, F(R(_n)), F64(2))), Flag(Less(p, F(R(_t)))));
  }

  /// <summary>A variable that is only compared with whole numbers is an integer (#3905); one read as a double anywhere stays one.</summary>
  [TestCaseSource(nameof(Compared))]
  public void AVariableOnlyCompared_IsAnIntegerWhereThatCostsNoConversion(string _, string type, IrModule module) {
    Holds(type, module);
    Assert.That(Doubles(FloatCounters.Run(module)), Is.LessThanOrEqualTo(Doubles(module)));
  }

  /// <summary>The bound of a search and the counter below it, neither of which a conversion reads (#3905).</summary>
  [TestCase("let t = 0; const start = Math.max(0, n - 3); for (let k = n; k >= start; k--) t = (t * 7 + 1) | 0; return t;", "start", Whole)]
  [TestCase("let t = 0; const start = Math.max(0, n - 3); for (let k = n; k >= start; k--) t = (t * 7 + 1) | 0; return t + start * d;", "start", Double)]
  public void TheBoundOfASearch_IsAnInteger(string body, string local, string type) => Holds(type, Script(body), local);

  /// <summary>Of a chain of copies whose last one is read as a double each round frees one; a short one ends, a long one gives up with all others (#3905).</summary>
  [TestCase(1, Whole)]
  [TestCase(3, Whole)]
  [TestCase(4, Double)]
  [TestCase(9, Double)]
  public void AChainOfCopies_EndsTheRounds(int length, string type) {
    var copies = Enumerable.Range(0, length).Select(index => L($"c{index}", IrType.F64)).ToArray();
    var chain = copies.Select((copy, index) => new IrDeclare(copy, index == 0 ? F(R(_n)) : R(copies[index - 1])));
    var module = Module([Set(_p, F(R(_n))), new IrIf(Less(R(_p), F64(3)), Block(Set(_t, I(5))), null), .. chain,
      new IrIf(Less(R(copies[^1]), R(_d)), Block(Set(_t, Plus(R(_t), I(1)))), null)]);
    Holds(type, module);
  }

  private static IEnumerable<TestCaseData> Accesses() {
    var array = L("a", IrType.Array(IrType.I32));
    var list = L("l", IrType.List(IrType.I32));
    var p = R(_p);
    IrExpr At(double behind) => Int(Plus(p, F64(behind)), IrConversion.Trap);
    IrExpr Element(IrExpr index) => new IrArrayLoad(R(array), index);
    IrAssign Take(IrExpr value) => Set(_t, Plus(Bin(IrBinaryOp.Multiply, R(_t), I(31)), value));
    // Half of the number is left behind each pass, so that neither a condition nor the passes say anything of p.
    TestCaseData Case(string name, string type, params IrStmt[] pass) => new(name, type, Module(
      new IrDeclare(array, new IrNewArray(IrType.Array(IrType.I32), I(41))), new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])),
      new IrStore(R(array), I(3), I(7)), new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), I(5)])),
      new IrWhile(Bin(IrBinaryOp.Greater, R(_n), I(0)), Block([.. pass, Set(_n, Bin(IrBinaryOp.ShiftRight, R(_n), I(1)))])), Set(_t, Plus(R(_t), Int(p)))));
    yield return Case("the last element of a block", Whole, Take(Element(At(0))), Take(Element(At(3))), Step(_p, 4));
    yield return Case("the element in front of the last", Whole, Take(Element(At(2))), Step(_p, 3));
    yield return Case("two steps behind the element", Long, Take(Element(At(0))), Step(_p, 2));
    yield return Case("an element written", Whole, new IrStore(R(array), At(3), R(_t)), Step(_p, 4));
    yield return Case("an element of a list", Whole, Take(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(list), At(0)])), Step(_p, 1));
    yield return Case("an element of a list written", Whole, new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(list), At(0), I(2)])), Step(_p, 1));
    yield return Case("a conversion that traps", Long, Take(At(0)), Step(_p, 1));
    yield return Case("a conversion that saturates", Double, Take(Int(p)), Step(_p, 1));
    yield return Case("a step without an access", Double, Step(_p, 4), Take(Int(p)));
    yield return Case("an access on one way only", Double, new IrIf(Bin(IrBinaryOp.Greater, R(_n), I(8)), Block(Take(Element(At(0)))), null), Step(_p, 1));
    yield return Case("an access behind a test only", Double, new IrIf(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, R(_n), I(8)), Bin(IrBinaryOp.Equal, Element(At(0)), I(0))), Block(Take(I(1))), null), Step(_p, 1));
    yield return Case("the index steps", Double, Take(Element(Int(new IrStep(p, true, true, false), IrConversion.Trap))));
    yield return Case("the value written steps", Long, new IrStore(R(array), At(0), Int(new IrStep(p, true, true, false))));
    yield return Case("an index that is no whole number", Double, Take(Element(Int(R(_d), IrConversion.Trap))), Step(_p, 1));
    yield return Case("an access that is caught", Double, new IrTry(Block(Take(Element(At(0)))), [new IrCatch(IrExceptionClass.Exception, null, null, Block(Take(I(1))))], null), Step(_p, 1));
  }

  /// <summary>An access that did not trap bounds its index like a condition (#3907): <c>a[p + 3]</c> in front of <c>p += 4</c>.</summary>
  [TestCaseSource(nameof(Accesses))]
  public void AnAccess_BoundsItsIndex(string _, string type, IrModule module) => Holds(type, module);

  /// <summary>The walk over blocks of a message, whose condition only counts what is left: an access bounds the position (#3907), and so do the passes (#3951).</summary>
  [TestCase("let t = 0; const s = new Uint8Array(41); s[9] = 5; let left = s.length; let p = 0; while (left > 16) { const x = s[p]; const y = s[p + 15]; t = (t * 7 + x + y) | 0; p += 16; left -= 16; } return t;", "p", Whole)]
  [TestCase("let t = 0; const s = new Uint8Array(41); s[9] = 5; let left = s.length; let p = 0; while (left > 16) { t ^= s[p] ^ s[p + 15]; p += 16; left -= 16; } return t;", "p", Whole)]
  [TestCase("let t = 0; const s = new Uint8Array(41); s[9] = 5; let left = s.length; let p = 0; while (left > 16) { t = (t * 7 + 1) | 0; p += 16; left -= 16; } return t + (p | 0);", "p", Whole)]
  public void ABlockOfAMessage_BoundsItsPosition(string body, string local, string type) => Holds(type, Script(body), local);

  private static IEnumerable<TestCaseData> Passes() {
    var (n, p, q, m) = (R(_n), R(_p), R(_q), L("m", IrType.I32));
    var positive = Bin(IrBinaryOp.Greater, n, I(0));
    // Another end of the loop, which says nothing of its passes.
    var few = FloatCountersTests.Less(R(_t), I(100));
    var another = Set(_t, Bin(IrBinaryOp.Or, Bin(IrBinaryOp.ShiftLeft, R(_t), I(1)), I(1)));
    IrAssign Less(IrLocal local, int by) => Set(local, Bin(IrBinaryOp.Subtract, R(local), I(by)));
    TestCaseData Loop(string name, string type, params IrStmt[] body) => new(name, type, Module([new IrDeclare(_q, F64(0)), .. body, Take(_p)]));
    TestCaseData While(string name, string type, IrExpr condition, params IrStmt[] pass) => Loop(name, type, new IrWhile(condition, Block(pass)));

    // The least and the most a pass adds, whichever way it goes.
    yield return While("a count down", Whole, positive, Step(_p, 1), Less(_n, 1));
    yield return While("a count up", Whole, FloatCountersTests.Less(n, I(50)), Step(_p, 1), Set(_n, Plus(n, I(7))));
    yield return While("a position that falls", Whole, positive, Step(_p, -1), Less(_n, 1));
    yield return While("a count of doubles", Whole, Bin(IrBinaryOp.LogicalAnd, FloatCountersTests.Less(q, F64(40)), Bin(IrBinaryOp.NotEqual, n, I(3))), Step(_q, 4), Step(_p, 1000));
    yield return While("two steps on two ways", Whole, positive, new IrIf(FloatCountersTests.Less(n, I(5)), Block(Step(_p, 3), Less(_n, 3)), Block(Step(_p, 1), Less(_n, 4))), Less(_n, 1));
    yield return While("a sum with the variable behind", Whole, positive, Set(_p, Plus(F64(1), p)), Less(_n, 1));
    yield return While("a step by what another variable holds", Long, positive, Set(_p, Plus(p, F(Bin(IrBinaryOp.And, n, I(7))))), Less(_n, 1));
    yield return While("a step with an operator", Whole, positive, new IrExprStmt(new IrStep(p, true, true, false)), new IrExprStmt(new IrStep(n, false, false, false)));
    yield return While("a step that traps", Whole, positive, Step(_p, 1), Set(_n, Bin(IrBinaryOp.SubtractChecked, n, I(1))));
    yield return While("a count in a double and back", Whole, positive, Step(_p, 1), Set(_n, Int(Plus(F(n), F64(-1)))));
    yield return While("a count cut to 32 bits", Whole, positive, Step(_p, 1), Set(_n, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [Plus(F(n), F64(-1))])));
    yield return While("a count in the condition", Double, Bin(IrBinaryOp.Greater, new IrStep(n, false, true, false), I(0)), Step(_p, 1));
    yield return While("a pass cut short", Whole, positive, Less(_n, 1), Step(_p, 1), new IrIf(FloatCountersTests.Less(n, I(3)), Block(new IrContinue()), null), Step(_p, -1));
    yield return While("the last pass left", Whole, positive, Step(_p, 1), new IrIf(FloatCountersTests.Less(n, I(3)), Block(new IrBreak()), null), Less(_n, 1));
    yield return While("an end in the middle", Whole, B(true), new IrIf(FloatCountersTests.Less(n, I(3)), Block(new IrBreak()), null), Step(_p, 1), Less(_n, 1));
    yield return Loop("a loop tested behind", Whole, new IrIf(positive, Block(new IrDoWhile(Block(Step(_p, 1), Less(_n, 1)), positive)), null));
    yield return Loop("a loop with a step", Whole, new IrFor(positive, Block(Less(_n, 1)), Block(Step(_p, 1))));
    yield return While("a loop inside", Whole, positive, new IrDeclare(m, I(4)), new IrWhile(Bin(IrBinaryOp.Greater, R(m), I(0)), Block(Step(_p, 1), Less(m, 1))), Less(_n, 5));
    var shared = Block(Step(_p, 1), Less(m, 1));
    var inner = new IrWhile(Bin(IrBinaryOp.Greater, R(m), I(0)), shared);
    yield return Loop("a block of two loops", Whole, new IrDeclare(m, I(4)), inner, new IrWhile(positive, Block(Set(m, I(4)), inner, Less(_n, 5))));
    yield return While("a loop inside whose passes are not known", Double, positive, Set(_t, n), new IrWhile(Bin(IrBinaryOp.Greater, R(_t), I(0)), Block(Step(_p, 1), Set(_t, Bin(IrBinaryOp.ShiftRight, R(_t), I(1))))), Less(_n, 1));

    // The last value: 2^31 - 1 passes at most.
    yield return While("to 2^31 - 1, and one more", Long, positive, Step(_p, 1), Less(_n, 1), Step(_p, 1), Step(_p, -1));
    yield return Loop("from 1 to 2^31", Long, Set(_p, F64(1)), new IrWhile(positive, Block(Step(_p, 1), Less(_n, 1))));
    yield return Loop("to 2^52", Long, new IrWhile(positive, Block(Step(_p, 2097152), Less(_n, 1))));
    yield return Loop("to 2^53", Double, Set(_p, F64(4194304)), new IrWhile(positive, Block(Step(_p, 4194304), Less(_n, 1))));

    // What says nothing of the passes.
    yield return While("a way without the count", Double, positive, Step(_p, 1), new IrIf(FloatCountersTests.Less(n, I(3)), Block(Less(_n, 1)), Block(Set(_n, Bin(IrBinaryOp.ShiftRight, n, I(1))))));
    yield return While("a count that may stand still", Double, Bin(IrBinaryOp.LogicalAnd, positive, few), Step(_p, 1), Set(_n, Bin(IrBinaryOp.Subtract, n, Bin(IrBinaryOp.And, n, I(8)))), another);
    yield return While("a count written anew", Double, positive, Step(_p, 1), Less(_n, 1), Set(_n, Bin(IrBinaryOp.ShiftRight, n, I(1))));
    yield return While("a count from something else", Double, positive, Step(_p, 1), Set(_n, Bin(IrBinaryOp.Subtract, I(0), n)));
    yield return While("a count that may wrap", Double, Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.NotEqual, n, I(0)), few), Step(_p, 1), Less(_n, 1 << 30), another);
    yield return While("a step of an unknown double", Double, positive, Set(_p, Plus(p, R(_d))), Less(_n, 1));
    yield return While("a position doubled", Double, positive, Step(_p, 1), Set(_p, Plus(p, p)), Less(_n, 1));
    yield return While("a count that is caught", Double, positive, Step(_p, 1), new IrTry(Block(Less(_n, 1)), [new IrCatch(IrExceptionClass.Exception, null, null, Block())], null));
    yield return While("a count a finally writes", Double, positive, new IrTry(Block(Less(_n, 1)), [], Block(Step(_p, 1), Set(_n, Bin(IrBinaryOp.ShiftRight, n, I(1))))));
  }

  /// <summary>What each pass takes from one variable bounds the passes, and they bound what each of them adds to another one (#3951).</summary>
  [TestCaseSource(nameof(Passes))]
  public void ThePassesOfALoop_BoundItsVariables(string _, string type, IrModule module) => Holds(type, module);

  /// <summary>The loops over a message whose reads give nothing behind its end, as ciphers write them (#3951).</summary>
  [TestCase("let t = 0; const s = new Uint8Array(41); s[9] = 5; let left = s.length; let p = 0; while (left > 16) { for (let k = 0; k < 16; ++k) t = (t * 7 + (s[p + k] | 0)) | 0; p += 16; left -= 16; } for (let k = 0; k < left; ++k) t ^= s[p + k]; return t;", Whole)]
  [TestCase("let t = 0; const s = new Uint8Array(41); s[9] = 5; let left = s.length; let p = 0; while (left > 0) { const size = Math.min(left, 16); for (let k = 0; k < size; ++k) t ^= s[p + k]; p += size; left -= size; } return t;", Long)]
  [TestCase("let t = 0; const s = new Uint8Array(41); s[9] = 5; let left = s.length; let p = 0; while (left > 16) { t ^= s[p] ^ s[p + 15]; p += 16; if (t !== 5) left -= 16; } return t;", Double)]
  public void AMessageReadPastItsEnd_BoundsItsPosition(string body, string type) => Holds(type, Script(body));

  /// <summary>Test design 12: a module without such a variable, and one the pass has seen, are left as they are.</summary>
  [Test]
  public void ASecondRun_ChangesNothing() {
    var none = Module(Set(_t, R(_n)));
    Assert.That(FloatCounters.Run(none), Is.SameAs(none));
    var once = FloatCounters.Run(Module(new IrWhile(Less(R(_p), F(R(_n))), Block(Take(_p), Step(_p, 2)))));
    Assert.That(FloatCounters.Run(once), Is.SameAs(once));
  }

  /// <summary>A write the function never gets to does not widen the variable, whatever it writes.</summary>
  [TestCase(4503599627370495.0)]
  [TestCase(7.0)]
  [TestCase(0.5)]
  public void AWriteNeverReached_LeavesTheInteger(double value)
    => Holds(Whole, Module(Set(_p, F64(5)), new IrIf(Bin(IrBinaryOp.Greater, R(_p), F64(6)), Block(Set(_p, F64(value))), null), Take(_p)));

  /// <summary>A function of loops too deep to search knows nothing in them, and is right all the same.</summary>
  [Test]
  public void DeepLoops_EndTheSearch() {
    var counters = Enumerable.Range(0, 10).Select(index => L($"c{index}", IrType.F64)).ToArray();
    var body = Block(counters.Select(IrStmt (counter) => Take(counter)).ToArray());
    foreach (var counter in counters)
      body = Block(new IrDeclare(counter, F64(0)), new IrWhile(Less(R(counter), F64(2)), Block([.. body.Statements, Step(counter, 1)])));
    var module = Module(body);
    Assert.That(TypeOf(module, "c9"), Is.EqualTo(Double));
    Assert.That(Called(FloatCounters.Run(module), "f", 1, 0.5), Is.EqualTo(Called(module, "f", 1, 0.5)));
  }

  /// <summary>Test design 13: programs drawn at random give what they gave before the pass.</summary>
  [TestCase(0, 12)]
  [TestCase(12, 100, Category = "Slow")]
  [TestCase(100, 200, Category = "Slow")]
  public void DrawnPrograms_KeepTheirValues(int first, int end) {
    var changed = 0;
    // A round of its own seed: one that fails is found again by its number.
    for (var round = first; round < end; ++round) {
      var module = new Drawn(new Random(round)).Module();
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      Same(module);
      if (!ReferenceEquals(FloatCounters.Run(module), module))
        ++changed;
    }

    Assert.That(changed, Is.GreaterThan((end - first) / 4), "the programs have too few counters");
  }

  /// <summary>Programs that read and write elements give what they gave, and trap where they did (#3907).</summary>
  [TestCase(0, 40)]
  [TestCase(40, 200, Category = "Slow")]
  public void DrawnAccesses_KeepTheirValuesAndTraps(int first, int end) {
    var changed = 0;
    var ends = 0;
    for (var round = first; round < end; ++round) {
      var module = new Drawn(new Random(round), true).Module();
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      Same(module);
      if (!ReferenceEquals(FloatCounters.Run(module), module))
        ++changed;
      ends += Arguments.Count(n => !Called(module, "f", n, n / 2.0).Contains(':'));
    }

    Assert.That(changed, Is.GreaterThan((end - first) / 4), "the programs have too few counters");
    Assert.That(ends, Is.GreaterThan(end - first), "the programs trap too often");
  }

  /// <summary>
  /// A function of three doubles in random loops, choices and handlers. Every loop also ends after a few passes, and
  /// the doubles are seen as integers, compared, and by the sign of their reciprocal, which tells -0 from 0.
  /// </summary>
  /// <param name="random">Where the choices come from.</param>
  /// <param name="accesses">Whether elements of an array are read and written, most of them inside it.</param>
  /// <param name="calls">Whether there are functions of the module beside it, which it and those behind them call (#3957).</param>
  internal sealed class Drawn(Random random, bool accesses = false, bool calls = false) {

    private static readonly IrLocal _array = L("a", IrType.Array(IrType.I32));

    private static readonly IrLocal[] _doubles = [_p, _q, L("r", IrType.F64)];

    private readonly List<IrLocal> _fuel = [];

    /// <summary>Whether a <c>finally</c> is drawn, which nothing may leave.</summary>
    private bool _final;

    /// <summary>How many functions there are to call.</summary>
    private int _functions;

    /// <summary>What a function that ends early gives.</summary>
    private IrExpr _result = R(_t);

    public IrModule Module() {
      var own = calls ? Enumerable.Range(0, 3).Select(this.Own).ToList() : [];
      this._result = R(_t);
      var body = this.Block(4, 0, false);
      return new("Drawn", [.. own, Function("f", IrType.I32, [_n, _d], [
        new IrDeclare(_t, I(0)), .. accesses ? [new IrDeclare(_array, new IrNewArray(_array.Type, I(300)))] : (IrStmt[])[], .. _doubles.Select(local => new IrDeclare(local, this.Constant())), .. body.Statements,
        .. _doubles.Select(local => Take(local)), new IrReturn(R(_t))
      ])]);
    }

    /// <summary>A function of two doubles that gives one, and calls those in front of it.</summary>
    private IrFunction Own(int index) {
      this._functions = index;
      this._fuel.Clear();
      this._result = this.Any();
      var body = this.Block(3, 1, false);
      this._functions = index + 1;
      return Function($"g{index}", false, IrType.F64, [_n, _p, _q], [new IrDeclare(_t, I(0)), new IrDeclare(_doubles[2], this.Constant()), .. body.Statements, new IrReturn(random.Next(3) == 0 ? F(R(_t)) : this._result)]);
    }

    /// <summary>A call of one of the functions, most often with whole numbers.</summary>
    private IrCall Call(int depth) => new($"g{random.Next(this._functions)}", IrType.F64, [R(_n), .. Enumerable.Range(0, 2).Select(_ => random.Next(3) == 0 ? this.Value(depth + 1) : F(random.Next(2) == 0 ? R(_n) : I(random.Next(-3, 9))))]);

    private IrLocalRef Any() => R(_doubles[random.Next(3)]);

    private IrConst Constant() => F64(random.Next(24) switch { 0 => 0.5, 1 => -0.0, 2 => 2147483647, 3 => 4503599627370495, var other => other - 9 });

    private IrExpr Value(int depth) => this._functions > 0 && depth < 3 && random.Next(4) == 0 ? this.Call(depth) : random.Next(depth > 2 ? 3 : 16) switch {
      0 => this.Any(),
      1 => this.Constant(),
      2 => F(R(_n)),
      3 => new IrBind(_doubles[random.Next(3)], this.Value(depth + 1)),
      4 or 5 or 6 => Plus(this.Any(), this.Constant()),
      7 => Bin(IrBinaryOp.Subtract, this.Value(depth + 1), this.Value(depth + 1)),
      8 => Bin(IrBinaryOp.Multiply, this.Value(depth + 1), this.Constant()),
      9 => Bin(IrBinaryOp.Remainder, this.Value(depth + 1), this.Value(depth + 1)),
      10 => new IrUnary(IrUnaryOp.Negate, this.Value(depth + 1)),
      11 => new IrConditional(this.Test(depth + 1), this.Value(depth + 1), this.Value(depth + 1)),
      12 => new IrStep(this.Any(), random.Next(2) == 0, random.Next(2) == 0, false),
      13 => Least(this.Value(depth + 1), this.Value(depth + 1)),
      14 => Most(this.Value(depth + 1), this.Value(depth + 1)),
      _ => F(Int(this.Value(depth + 1)))
    };

    private IrExpr Number(int depth) => random.Next(5) switch {
      0 => Int(this.Value(depth + 1), IrConversion.Trap),
      1 => new IrConvert(IrType.U32, Int(this.Value(depth + 1))),
      2 => new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [this.Value(depth + 1)]),
      3 => new IrConvert(IrType.U8, this.Value(depth + 1), IrConversion.Saturate),
      _ => Int(this.Value(depth + 1))
    };

    private IrExpr Test(int depth) {
      var op = IrBinaryOp.Equal + random.Next(6);
      return random.Next(depth > 2 ? 3 : 7) switch {
        0 or 1 => Bin(op, this.Any(), this.Value(depth + 1)),
        2 => Bin(op, this.Constant(), this.Any()),
        3 => Bin(IrBinaryOp.LogicalAnd, this.Test(depth + 1), this.Test(depth + 1)),
        4 => Bin(IrBinaryOp.LogicalOr, this.Test(depth + 1), this.Test(depth + 1)),
        5 => new IrUnary(IrUnaryOp.LogicalNot, this.Test(depth + 1)),
        _ => Bin(op, new IrConvert(IrType.I64, this.Number(depth + 1)), new IrConvert(IrType.I64, R(_t)))
      };
    }

    private IrBlock Block(int length, int depth, bool leaves) => Backends.Cpp.CppTestHarness.Block([.. Enumerable.Range(0, random.Next(1, length + 1)).SelectMany(_ => this.Statement(depth, leaves))]);

    /// <summary>A condition that ends a loop after a few passes.</summary>
    private (IrStmt Declared, IrExpr Condition) Loop() {
      var fuel = L($"fuel{this._fuel.Count}", IrType.I32);
      this._fuel.Add(fuel);
      return (new IrDeclare(fuel, I(random.Next(1, 7))),
        Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, new IrStep(R(fuel), false, true, false), I(0)), this.Test(1)));
    }

    /// <summary>An index that traps for a number beyond an int.</summary>
    private IrConvert Index() => Int(random.Next(6) == 0 ? this.Value(1) : Plus(this.Any(), F64(random.Next(12))), IrConversion.Trap);

    private IEnumerable<IrStmt> Statement(int depth, bool leaves) {
      if (accesses && random.Next(3) == 0)
        return [random.Next(3) == 0 ? new IrStore(R(_array), this.Index(), Int(this.Value(1))) : Set(_t, Plus(R(_t), new IrArrayLoad(R(_array), this.Index())))];

      switch (random.Next(depth > 2 ? 6 : 13)) {
        case 0 or 1:
          return [Set(_doubles[random.Next(3)], this.Value(0))];
        case 2:
          return [Take(_doubles[random.Next(3)])];
        case 3:
          return [Set(_t, Plus(R(_t), new IrConvert(IrType.I32, this.Number(0))))];
        case 4:
          return [Set(_t, Bin(IrBinaryOp.Xor, R(_t), Int(Bin(IrBinaryOp.Divide, F64(1), this.Any()))))];
        case 5:
          return leaves ? [new IrIf(this.Test(1), Backends.Cpp.CppTestHarness.Block(random.Next(3) switch { 0 => new IrContinue(), 1 when !this._final => new IrReturn(this._result), _ => new IrBreak() }), null)] : [];
        case 6 or 7:
          return [new IrIf(this.Test(0), this.Block(3, depth + 1, leaves), random.Next(2) == 0 ? null : this.Block(3, depth + 1, leaves))];
        case 8: {
          var (declared, condition) = this.Loop();
          return [declared, new IrFor(condition, this.Block(3, depth + 1, true), Backends.Cpp.CppTestHarness.Block(Step(_doubles[random.Next(3)], random.Next(1, 4))))];
        }
        case 9: {
          var (declared, condition) = this.Loop();
          return [declared, new IrDoWhile(this.Block(3, depth + 1, true), condition)];
        }
        case 10: {
          var sections = Enumerable.Range(0, 3).Select(label => new IrSwitchSection([label], label == 2 && random.Next(2) == 0, this.Block(2, depth + 1, leaves))).ToList();
          return [new IrSwitch(Bin(IrBinaryOp.And, R(_t), I(3)), sections)];
        }
        case 11: {
          var clause = new IrCatch(IrExceptionClass.Exception, null, null, this.Block(2, depth + 1, leaves));
          var outer = this._final;
          this._final = true;
          var final = random.Next(2) == 0 ? this.Block(2, depth + 1, false) : null;
          this._final = outer;
          return [new IrTry(this.Block(3, depth + 1, leaves), final is not null && random.Next(2) == 0 ? [] : [clause], final)];
        }
        default: {
          var (declared, condition) = this.Loop();
          return [declared, new IrWhile(condition, this.Block(4, depth + 1, true))];
        }
      }
    }

  }

}
