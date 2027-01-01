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
/// Remainders of doubles that only hold whole numbers are remainders of integers in C++ where they are converted to an
/// integer or compared (#4316). Every module is run by the interpreter before and after. The C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppIntegerRemainderTests {

  private static readonly IrLocal _a = L("a", IrType.I32);
  private static readonly IrLocal _b = L("b", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrModuleConst _rows = new("ROWS", IrType.I32, [8]);
  private static readonly IrGlobal _calls = new("calls", IrType.I32, I(0));

  private static readonly int[] _numbers = [int.MinValue, int.MinValue + 1, -7, -1, 0, 1, 4, 7, int.MaxValue];

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrBinary Mod(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Remainder, left, right);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Times(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Multiply, left, right);

  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrIntrinsic Word(IrExpr value, IrType? type = null) => new(type == IrType.U32 ? IrIntrinsicOp.ToUint32 : IrIntrinsicOp.ToInt32, type ?? IrType.I32, [value]);

  private static IrBinary And(IrExpr value, long mask) => Bin(IrBinaryOp.And, value, I(mask));

  private static IrModule Module(IrExpr value, params IrStmt[] before) => new("M", [
    Function("f", value.Type, [_a, _b, _x], [.. before, new IrReturn(value)]),
    Function("g", IrType.I32, [_a], new IrGlobalAssign(_calls, R(_a)), new IrReturn(R(_a)))
  ]) { Globals = [_calls], Constants = [_rows] };

  /// <summary>What <c>f</c> gives: its value, or that it traps, a division by 0 as well as the conversion of the NaN.</summary>
  private static string Ran(IrModule module, int a, int b) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, a), IrValue.Of(IrType.I32, b), IrValue.Of(2.5)]);
    return ran.Trap is null ? $"{ran.Value}" : "trap";
  }

  /// <summary>The value <c>f</c> returns afterwards; the module is well typed, gives what it gave and is not changed again.</summary>
  private static IrExpr After(IrModule module) {
    var lowered = CppIntegerRemainders.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(lowered)), Is.Empty);
    foreach (var a in _numbers)
      foreach (var b in _numbers)
        Assert.That(Ran(lowered, a, b), Is.EqualTo(Ran(module, a, b)), $"f({a}, {b})");
    Assert.That(CppIntegerRemainders.Run(lowered), Is.SameAs(lowered));

    return lowered.Functions[0].Body.Statements.OfType<IrReturn>().Last().Value!;
  }

  /// <summary>The types of the remainders in the value afterwards.</summary>
  private static string Types(IrExpr value, params IrStmt[] before)
    => string.Join(" ", IrTree.Nodes(After(Module(value, before))).OfType<IrBinary>().Where(node => node.Op == IrBinaryOp.Remainder).Select(node => node.Type.ToString()));

  private static IrBinary Both => Mod(Float(And(R(_a), 1023)), Float(R(_b)));

  [Test]
  public void AnIndex_IsARemainderOfIntegers() => Assert.Multiple(() => {
    Assert.That(Types(Index(Both)), Is.EqualTo("i32"), "a divisor that may be 0");
    Assert.That(Types(Index(Mod(Float(R(_a)), Float(R(_b))))), Is.EqualTo("i64"), "the least i32 by -1");
    Assert.That(Types(Index(Mod(Float(R(_a)), F64(8)))), Is.EqualTo("i32"), "the least i32 by another number");
    Assert.That(Types(Index(Mod(Float(And(R(_a), 7)), Float(new IrConstRef(_rows))))), Is.EqualTo("i32"), "a named constant");
    Assert.That(Types(Index(Mod(Add(Mod(Float(And(R(_a), 63)), F64(12)), F64(12)), F64(12)))), Is.EqualTo("i32 i32"), "one in another");
    Assert.That(Types(Index(Add(Both, F64(1)))), Is.EqualTo("i32"), "in a sum");
    Assert.That(Types(new IrConvert(IrType.U8, Mod(Float(And(R(_a), 1023)), F64(256)), IrConversion.Trap)), Is.EqualTo("i32"), "a byte");
    Assert.That(Types(new IrConvert(IrType.U8, Mod(Float(And(R(_a), 1023)), F64(257)), IrConversion.Trap)), Is.EqualTo("i32"), "a byte that may be too large");
  });

  [Test]
  public void ATrapInsideASum_IsNotAheadOfAnEffect() {
    var effect = Float(new IrCall("g", IrType.I32, [I(9)]));
    int CallsOf(IrModule module) {
      var read = module with { Functions = [.. module.Functions, Function("h", IrType.I32, [_a, _b, _x], new IrTry(Block(new IrExprStmt(new IrCall("f", IrType.I32, [R(_a), R(_b), R(_x)]))), [new IrCatch(IrExceptionClass.Exception, null, null, Block())], null), new IrReturn(new IrGlobalRef(_calls)))] };
      return (int)Eval(read, "h", 1, 0, 2.5)!;
    }

    Assert.Multiple(() => {
      foreach (var (value, types) in new[] { (Index(Add(Both, effect)), "f64"), (Index(Mod(Float(And(R(_a), 7)), Add(effect, Float(R(_b))))), "i64") }) {
        Assert.That(Types(value), Is.EqualTo(types));
        Assert.That(CallsOf(CppIntegerRemainders.Run(Module(value))), Is.EqualTo(9).And.EqualTo(CallsOf(Module(value))));
      }
    });
  }

  /// <summary>A remainder from 0 to 6.</summary>
  private static IrBinary Small => Mod(Float(And(R(_a), 63)), F64(7));

  /// <summary>A number from 1 to 8.</summary>
  private static IrConvert From1 => Float(Add(And(R(_b), 7), I(1)));

  private static IrIntrinsic Cut(IrIntrinsicOp op, IrExpr left, IrExpr right) => new(op, IrType.F64, [Bin(IrBinaryOp.Divide, left, right)]);

  [Test]
  public void ADouble_IsMadeOfARemainderOfIntegers() => Assert.Multiple(() => {
    Assert.That(After(Module(Small)), Is.EqualTo(Float(Mod(And(R(_a), 63), I(7)))));
    Assert.That(After(Module(Bin(IrBinaryOp.Less, Small, F64(1.5)))), Is.EqualTo(Bin(IrBinaryOp.Less, Float(Mod(And(R(_a), 63), I(7))), F64(1.5))), "compared with a fraction");
    Assert.That(After(Module(Bin(IrBinaryOp.Less, R(_x), Small))), Is.EqualTo(Bin(IrBinaryOp.Less, R(_x), Float(Mod(And(R(_a), 63), I(7))))), "compared with a variable");
    Assert.That(After(Module(Bin(IrBinaryOp.Divide, Small, F64(4)))), Is.EqualTo(Bin(IrBinaryOp.Divide, Float(Mod(And(R(_a), 63), I(7))), F64(4))), "in a quotient");
    Assert.That(Types(Mod(Float(And(R(_a), 63)), From1)), Is.EqualTo("i32"), "by a number from 1 on");
    Assert.That(Types(Times(Small, F64(3))), Is.EqualTo("i32"), "in a product");
    Assert.That(Types(Bin(IrBinaryOp.Subtract, F64(0), Mod(Float(R(_a)), F64(7)))), Is.EqualTo("i32"), "0 - -0 is 0");
    Assert.That(Types(Add(Mod(Float(R(_a)), F64(7)), F64(1))), Is.EqualTo("i32"), "-0 + 1 is 1");
  });

  [Test]
  public void AProductThatMayBeLessZero_StaysADouble() => Assert.Multiple(() => {
    var small = Float(Mod(And(R(_a), 63), I(7)));
    Assert.That(After(Module(Times(Small, F64(-3)))), Is.EqualTo(Times(small, F64(-3))));
    Assert.That(After(Module(Times(F64(-3), Small))), Is.EqualTo(Times(F64(-3), small)));
    Assert.That(After(Module(Times(F64(-0.0), Small))), Is.EqualTo(Times(F64(-0.0), small)));
  });

  [Test]
  public void AQuotientCutToAWholeNumber_IsOneOfIntegers() => Assert.Multiple(() => {
    IrExpr Of(IrExpr value) => After(Module(value));
    var quotient = Bin(IrBinaryOp.Divide, And(R(_a), 1023), I(8));
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, Float(And(R(_a), 1023)), F64(8))), Is.EqualTo(Float(quotient)));
    Assert.That(Of(Cut(IrIntrinsicOp.Truncate, Float(And(R(_a), 1023)), F64(8))), Is.EqualTo(Float(quotient)));
    Assert.That(Of(Index(Cut(IrIntrinsicOp.Floor, Float(And(R(_a), 1023)), F64(8)))), Is.EqualTo(quotient), "an index");
    Assert.That(Of(Cut(IrIntrinsicOp.Floor, Float(And(R(_a), 1023)), From1)), Is.EqualTo(Float(Bin(IrBinaryOp.Divide, And(R(_a), 1023), Add(And(R(_b), 7), I(1))))), "by a number from 1 on");
    Assert.That(Of(Mod(Cut(IrIntrinsicOp.Floor, Float(And(R(_a), 1023)), F64(8)), F64(3))), Is.EqualTo(Float(Mod(quotient, I(3)))), "in a remainder");
    Assert.That(Of(new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [Small])), Is.EqualTo(Float(Mod(And(R(_a), 63), I(7)))), "a whole number cut");
  });

  /// <summary>The quotient closest below a whole number a double below 2^53 can have: it is not rounded up to it.</summary>
  [TestCase(9007199254740991.0, 3.0, "i64")]
  [TestCase(9007199254740991.0, 4503599627370496.0, "i64")]
  [TestCase(9007199254740992.0, 3.0, "f64")]
  public void ALargeQuotient_IsNotRoundedUp(double factor, double by, string type) {
    var value = After(Module(Cut(IrIntrinsicOp.Floor, Times(Float(And(R(_a), 1)), F64(factor)), F64(by))));
    Assert.That(IrTree.Nodes(value).OfType<IrBinary>().Single(node => node.Op == IrBinaryOp.Divide).Type.ToString(), Is.EqualTo(type));
  }

  [Test]
  public void TheTruthOfARemainder_IsATestOfAnInteger() {
    IrExpr Truth(IrExpr value) => Bin(IrBinaryOp.Greater, new IrIntrinsic(IrIntrinsicOp.Abs, IrType.F64, [value]), F64(0));
    Assert.Multiple(() => {
      Assert.That(After(Module(Truth(Mod(Float(And(R(_a), 63)), F64(2))))), Is.EqualTo(Bin(IrBinaryOp.Greater, Mod(And(R(_a), 63), I(2)), I(0))));
      Assert.That(Types(Truth(Mod(Float(R(_a)), F64(2)))), Is.EqualTo("f64"), "of a number that may be below 0");
      Assert.That(Types(new IrIntrinsic(IrIntrinsicOp.Abs, IrType.F64, [Mod(F64(-0.0), From1)])), Is.EqualTo("i32"), "the magnitude of -0 is 0");
    });
  }

  [Test]
  public void AWord_NeedsADivisorThatIsNot0() => Assert.Multiple(() => {
    Assert.That(Types(Word(Both)), Is.EqualTo("f64"));
    Assert.That(Types(new IrConvert(IrType.I32, Both, IrConversion.Saturate)), Is.EqualTo("f64"));
    Assert.That(Types(Word(Mod(Float(R(_a)), F64(-7)))), Is.EqualTo("i32"), "below 0");
    Assert.That(Types(Word(Mod(Float(And(R(_a), 63)), F64(7)))), Is.EqualTo("i32"));
    Assert.That(Types(Word(Mod(Float(R(_a)), F64(7)), IrType.U32)), Is.EqualTo("i32"));
    Assert.That(Types(new IrConvert(IrType.I32, Mod(Float(R(_a)), F64(7)), IrConversion.Saturate)), Is.EqualTo("i32"));
    Assert.That(Types(new IrConvert(IrType.U8, Mod(Float(R(_a)), F64(7)), IrConversion.Saturate)), Is.EqualTo("f64"), "a negative one saturates");
  });

  [Test]
  public void AComparison_TestsTheDivisor() => Assert.Multiple(() => {
    IrExpr Of(IrBinaryOp op, IrExpr left, IrExpr right) => After(Module(Bin(op, left, right)));
    Assert.That(Of(IrBinaryOp.NotEqual, Both, F64(0)), Is.EqualTo(Bin(IrBinaryOp.LogicalOr, Bin(IrBinaryOp.Equal, R(_b), I(0)), Bin(IrBinaryOp.NotEqual, Mod(And(R(_a), 1023), R(_b)), I(0)))));
    Assert.That(Of(IrBinaryOp.Equal, Both, F64(3)), Is.EqualTo(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.NotEqual, R(_b), I(0)), Bin(IrBinaryOp.Equal, Mod(And(R(_a), 1023), R(_b)), I(3)))));
    Assert.That(Of(IrBinaryOp.Less, Both, F64(3)), Is.EqualTo(Bin(IrBinaryOp.Less, Both, F64(3))), "a NaN is not less");
    Assert.That(Of(IrBinaryOp.Less, Mod(Float(And(R(_a), 63)), F64(7)), F64(3)), Is.EqualTo(Bin(IrBinaryOp.Less, Mod(And(R(_a), 63), I(7)), I(3))));
    Assert.That(Types(Bin(IrBinaryOp.Equal, Mod(Float(R(_a)), F64(7)), Mod(Float(R(_b)), F64(7)))), Is.EqualTo("i32 i32"), "on both sides");
    Assert.That(Types(Bin(IrBinaryOp.NotEqual, Mod(Float(And(R(_a), 63)), Float(And(R(_b), 7))), Mod(Float(And(R(_b), 63)), Float(R(_a))))), Is.EqualTo("f64 f64"), "on both sides, the right one by 0");
    Assert.That(Types(Bin(IrBinaryOp.Equal, F64(3), Both)), Is.EqualTo("f64"), "on the right, not tested");
    Assert.That(Types(Bin(IrBinaryOp.NotEqual, Mod(Both, Float(R(_b))), F64(0))), Is.EqualTo("f64 f64"), "one inside that may be by 0");
    Assert.That(Types(Bin(IrBinaryOp.NotEqual, Mod(Float(R(_a)), Float(new IrCall("g", IrType.I32, [R(_b)]))), F64(0))), Is.EqualTo("f64"), "a divisor with an effect");
    Assert.That(Types(Bin(IrBinaryOp.NotEqual, Mod(Float(And(R(_a), 63)), Float(Bin(IrBinaryOp.Xor, And(R(_b), 7), I(1)))), F64(0))), Is.EqualTo("f64"), "a long divisor");
  });

  private const string Doubles = "std::fmod(static_cast<double>(";

  /// <summary>The C++ of a class whose method compares a remainder, and whether its result is the one of the interpreter for each size.</summary>
  private static string OfFields(string condition, string first = "") {
    var module = JavaScriptFrontend.Import("Block.mjs", $$"""
      class Block {
        constructor(size) { this.size = size | 0; this.data = [1, 2, 3, 4]; }
        reset(size) { this.size = size | 0; this.data = null; }
        odd() { {{first}} return {{condition}} ? 1 : 0; }
      }
      export function f(n) { return new Block(n).odd() | 0; }
      """).Module!;
    var legalized = CppEmitter.Legalize(module, () => PrecomputedImplementations.Module);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    foreach (var size in _numbers.Append(3).Append(-2))
      Assert.That(Eval(legalized, "f", (double)size), Is.EqualTo(Eval(module, "f", (double)size)), $"{size}");
    return CppEmitter.Emit(legalized).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
  }

  /// <summary>The test of an input length in the block ciphers of the Cipher corpus (#4460): what was read before is there, so that the test of the divisor may come first.</summary>
  [Test]
  public void TheLengthOfAField_IsDividedByAField() => Assert.Multiple(() => {
    const string empty = "if (this.data.length === 0) return 2;";
    Assert.That(OfFields("this.data.length % this.size !== 0", empty), Does.Contain("(this->size == 0) || ").And.Contain("% this->size) != 0").And.Not.Contain(Doubles).And.Not.Contain("ply_rem"));
    Assert.That(OfFields("this.data.length % this.size === 0", empty), Does.Contain("(this->size != 0) && ").And.Contain("% this->size) == 0").And.Not.Contain(Doubles).And.Not.Contain("ply_rem"));
    Assert.That(OfFields("this.data.length % this.size < 1", empty), Does.Contain(Doubles), "a NaN is not less");
    Assert.That(OfFields("this.data.length % this.size !== 0"), Does.Contain(Doubles), "a list that may be null traps ahead of the test");
  });

  /// <summary>A size of 0 does not hide the trap of an object that is null.</summary>
  [Test]
  public void AnObjectThatMayBeNull_KeepsTheDouble() {
    var type = new IrClassType("C");
    var size = new IrField("size", IrType.I32, false);
    type.Define([size]);
    type.Inherit(null, []);
    type.DefineMembers([], [], [], []);
    var o = L("o", IrType.Object(type));
    IrExpr value = Bin(IrBinaryOp.NotEqual, Mod(Float(And(R(_a), 63)), Float(new IrFieldLoad(R(o), size))), F64(0));
    IrModule Of(params IrStmt[] first) => new("M", [Function("f", IrType.Bool, [_a, o], [.. first, new IrReturn(value)])]) { Types = [type] };
    var open = Of();
    Assert.That(CppIntegerRemainders.Run(open), Is.SameAs(open));
    var tested = CppIntegerRemainders.Run(Of(new IrExprStmt(new IrFieldLoad(R(o), size))));
    Assert.That(IrVerifier.Verify(tested), Is.Empty);
    Assert.That(IrTree.Nodes(tested.Functions[0].Body).Any(node => node.Type == IrType.F64), Is.False, "read before, it is there");
  }

  /// <summary>The length of an array is a divisor like a field: read first only where the array is known to be there.</summary>
  [Test]
  public void TheLengthOfAnArray_IsADivisorWhereTheArrayIsThere() {
    var array = L("array", IrType.Array(IrType.I32));
    IrExpr value = Bin(IrBinaryOp.NotEqual, Mod(Float(And(R(_a), 63)), Float(new IrArrayLength(R(array)))), F64(0));
    IrModule Of(params IrStmt[] first) => new("M", [Function("f", IrType.Bool, [_a, array], [.. first, new IrReturn(value)])]);
    var open = Of();
    Assert.That(CppIntegerRemainders.Run(open), Is.SameAs(open));
    var tested = CppIntegerRemainders.Run(Of(new IrExprStmt(new IrArrayLength(R(array)))));
    Assert.That(IrVerifier.Verify(tested), Is.Empty);
    Assert.That(IrTree.Nodes(tested.Functions[0].Body).Any(node => node.Type == IrType.F64), Is.False, "read before, it is there");
  }

  /// <summary>Behind its test a division is the operator of C++, where the dividend is not the least integer; that one by -1 has no quotient, and a call between the two may give the divisor another value.</summary>
  [Test]
  public void ADivisionBehindATestOfItsDivisor_IsTheOperator() => Assert.Multiple(() => {
    string Of(IrBinaryOp both, IrBinaryOp test, IrExpr dividend, IrExpr? tested = null, IrBinaryOp op = IrBinaryOp.Remainder, IrType? type = null) {
      IrExpr divisor = type is null ? R(_b) : new IrConvert(type, R(_b));
      return CppEmitter.Emit(Module(Bin(both, Bin(test, tested ?? divisor, new IrConst(divisor.Type, 0)), Bin(IrBinaryOp.Equal, Bin(op, dividend, divisor), new IrConst(divisor.Type, 1))))).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    }

    Assert.That(Of(IrBinaryOp.LogicalOr, IrBinaryOp.Equal, And(R(_a), 7)), Does.Contain("(b == 0) || (((a & 7) % b) == 1)"));
    Assert.That(Of(IrBinaryOp.LogicalAnd, IrBinaryOp.NotEqual, And(R(_a), 7), op: IrBinaryOp.Divide), Does.Contain("(b != 0) && (((a & 7) / b) == 1)"));
    Assert.That(Of(IrBinaryOp.LogicalOr, IrBinaryOp.Equal, new IrConvert(IrType.I64, R(_a)), type: IrType.I64), Does.Not.Contain("ply_rem"), "a wider type");
    Assert.That(Of(IrBinaryOp.LogicalOr, IrBinaryOp.Equal, new IrConvert(IrType.U32, R(_a)), type: IrType.U32), Does.Not.Contain("ply_rem"), "no sign");
    Assert.That(Of(IrBinaryOp.LogicalOr, IrBinaryOp.Equal, R(_a)), Does.Contain("ply_rem"), "the least integer by -1");
    Assert.That(Of(IrBinaryOp.LogicalAnd, IrBinaryOp.Equal, And(R(_a), 7)), Does.Contain("ply_rem"), "behind a test for 0");
    Assert.That(Of(IrBinaryOp.LogicalOr, IrBinaryOp.NotEqual, And(R(_a), 7)), Does.Contain("ply_rem"), "behind the other test");
    Assert.That(Of(IrBinaryOp.LogicalOr, IrBinaryOp.Equal, And(R(_a), 7), R(_a)), Does.Contain("ply_rem"), "a test of another variable");
    Assert.That(Of(IrBinaryOp.LogicalOr, IrBinaryOp.Equal, And(new IrCall("g", IrType.I32, [R(_a)]), 7)), Does.Contain("ply_rem"), "a call in between");
  });

  [TestCase(3, 2147483644, "i32")]
  [TestCase(3, 2147483645, "i64")]
  public void APartialResult_GivesTheType(int mask, int added, string type)
    => Assert.That(Types(Index(Mod(Add(Float(And(R(_a), mask)), F64(added)), F64(7)))), Is.EqualTo(type));

  [TestCase(9007199254740991.0, "i64")]
  [TestCase(9007199254740992.0, "f64")]
  public void ADoubleThatMayRound_StaysOne(double factor, string type)
    => Assert.That(Types(Index(Mod(Times(Float(And(R(_a), 1)), F64(factor)), F64(7)))), Is.EqualTo(type));

  private static IEnumerable<TestCaseData> Others() {
    TestCaseData Case(string name, IrExpr value) => new TestCaseData(value).SetName($"AnotherRemainder_Stays({name})");
    yield return Case("of a variable", Index(Mod(R(_x), F64(7))));
    yield return Case("by a variable", Index(Mod(Float(And(R(_a), 63)), R(_x))));
    yield return Case("by a fraction", Index(Mod(Float(And(R(_a), 63)), F64(1.5))));
    yield return Case("by 0", Index(Mod(Float(And(R(_a), 63)), F64(0))));
    yield return Case("of a quotient", Index(Mod(Bin(IrBinaryOp.Divide, Float(And(R(_a), 63)), F64(4)), F64(7))));
    yield return Case("a double afterwards", Mod(Float(R(_a)), F64(7)));
    yield return Case("a double that may be -0 compared with a fraction", Bin(IrBinaryOp.Less, Mod(Float(R(_a)), F64(7)), F64(1.5)));
    yield return Case("a double by a number that may be 0", Both);
    yield return Case("less zero", Bin(IrBinaryOp.Subtract, Mod(Float(R(_a)), F64(7)), F64(0)));
    yield return Case("two that may be -0", Add(Mod(Float(R(_a)), F64(7)), F64(-0.0)));
    yield return Case("one that may be -0 times a number", Times(Mod(Float(R(_a)), F64(7)), F64(3)));
    yield return Case("of -0", Mod(F64(-0.0), From1));
    yield return Case("a quotient of a number below 0", Cut(IrIntrinsicOp.Floor, Float(R(_a)), F64(8)));
    yield return Case("a quotient cut of a number below 0", Cut(IrIntrinsicOp.Truncate, Float(R(_a)), F64(8)));
    yield return Case("a quotient by a number that may be 0", Cut(IrIntrinsicOp.Floor, Float(And(R(_a), 63)), Float(And(R(_b), 7))));
    yield return Case("a quotient of a variable", Cut(IrIntrinsicOp.Floor, R(_x), F64(8)));
    yield return Case("a quotient by a variable", Cut(IrIntrinsicOp.Floor, Float(And(R(_a), 63)), R(_x)));
    yield return Case("a quotient of -0", Cut(IrIntrinsicOp.Floor, F64(-0.0), From1));
    yield return Case("a quotient with its fraction", Bin(IrBinaryOp.Divide, Float(And(R(_a), 63)), F64(8)));
    yield return Case("the magnitude of a number below 0", new IrIntrinsic(IrIntrinsicOp.Abs, IrType.F64, [Mod(Float(R(_a)), F64(7))]));
    yield return Case("the magnitude of a quotient", new IrIntrinsic(IrIntrinsicOp.Abs, IrType.F64, [Bin(IrBinaryOp.Divide, Float(And(R(_a), 63)), F64(8))]));
  }

  [TestCaseSource(nameof(Others))]
  public void AnotherRemainder_Stays(IrExpr value) {
    var module = Module(value);
    Assert.That(CppIntegerRemainders.Run(module), Is.SameAs(module));
    Assert.That(After(module), Is.EqualTo(value));
  }

  [Test]
  public void AModuleWithoutARemainder_IsItself() {
    var module = Module(Index(Float(R(_a))));
    Assert.That(CppIntegerRemainders.Run(module), Is.SameAs(module));
  }

  [Test]
  public void AConditionOfALoop_KnowsNoRange() {
    var i = L("i", IrType.I32);
    var condition = Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(i), I(9)), Bin(IrBinaryOp.NotEqual, Mod(Add(Float(R(i)), F64(1)), F64(5)), F64(4)));
    var lowered = CppIntegerRemainders.Run(Module(R(i), new IrDeclare(i, I(0)), new IrWhile(condition, Block(new IrAssign(i, Add(R(i), I(1)))))));
    Assert.That(IrTree.Nodes(lowered.Functions[0].Body).OfType<IrBinary>().Single(node => node.Op == IrBinaryOp.Remainder).Type, Is.EqualTo(IrType.I64));
    Assert.That(Ran(lowered, 0, 0), Is.EqualTo("3"));
  }

  [Test]
  public void AnExpressionInTwoPlaces_IsWhatItIsInBoth() {
    var (i, s) = (L("i", IrType.I32), L("s", IrType.I32));
    var shared = Index(Mod(Add(Float(R(i)), F64(1)), F64(5)));
    string Of(IrExpr second) {
      var lowered = CppIntegerRemainders.Run(Module(R(s), new IrDeclare(i, I(3)), new IrDeclare(s, shared), new IrAssign(i, second), new IrAssign(s, Add(R(s), shared))));
      Assert.That(IrVerifier.Verify(lowered), Is.Empty);
      return string.Join(" ", IrTree.Nodes(lowered.Functions[0].Body).OfType<IrBinary>().Where(node => node.Op == IrBinaryOp.Remainder).Select(node => node.Type.ToString()));
    }

    Assert.That(Of(I(8)), Is.EqualTo("i32 i32"));
    Assert.That(Of(R(_a)), Is.EqualTo("i64 i64"));
  }

  private static IrTry Catching(IrClassType type) => new(Block(new IrExprStmt(I(0))), [new IrCatch(type, null, null, Block())], null);

  [Test]
  public void AModuleThatAsksForALibraryClass_KeepsTheTrap() => Assert.Multiple(() => {
    var caught = L("e", IrType.Object(IrExceptionClass.Exception));
    var overflow = IrType.Object(IrExceptionClass.OverflowException);
    IrTry Testing(IrExpr asked) => new(Block(new IrExprStmt(I(0))), [new IrCatch(IrExceptionClass.Exception, caught, null, Block(new IrExprStmt(asked)))], null);
    string Of(params IrStmt[] before) => string.Join(" ", IrTree.Nodes(CppIntegerRemainders.Run(Module(Index(Both), before)).Functions[0].Body.Statements.OfType<IrReturn>().Last().Value!).OfType<IrBinary>().Where(node => node.Op == IrBinaryOp.Remainder).Select(node => node.Type.ToString()));
    Assert.That(Of(Catching(IrExceptionClass.OverflowException)), Is.EqualTo("f64"), "a clause");
    Assert.That(Of(Catching(IrExceptionClass.Exception)), Is.EqualTo("i32"), "a clause for all");
    Assert.That(Of(Testing(new IrTypeTest(R(caught), overflow))), Is.EqualTo("f64"), "a test");
    Assert.That(Of(Testing(new IrCast(overflow, R(caught)))), Is.EqualTo("f64"), "a cast");
    Assert.That(Of(new IrExprStmt(new IrBlockValue(Block(Catching(IrExceptionClass.OverflowException)), I(0)))), Is.EqualTo("f64"), "inside an expression");
    Assert.That(Of(new IrExprStmt(IrLambda.Of([], IrType.I32, [], Block(Catching(IrExceptionClass.OverflowException), new IrReturn(I(0)))))), Is.EqualTo("f64"), "in a closure");
  });

  private static string Translated(TargetPassOptions? passes)
    => CppEmitter.Emit(CppEmitter.Legalize(JavaScriptFrontend.Import("Key.mjs", "/** @param {uint8[]} key */ export function f(key) { let s = 0; for (let i = 0; i < 7; i++) { const b = key[i % key.length]; s = (s * 3 + b) | 0; } return s; }").Module!, () => PrecomputedImplementations.Module, passes: passes)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [Test]
  public void TheOptions_SwitchItOff() => Assert.Multiple(() => {
    Assert.That(Translated(null), Does.Contain("ply_rem<std::int32_t>(i, ").And.Not.Contain("fmod"));
    Assert.That(Translated(TargetPassOptions.None), Does.Contain("std::fmod("));
    Assert.That(Translated(new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Does.Contain("std::fmod("));
  });

}
