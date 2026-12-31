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
/// Results that may be <c>-0</c> and are integers in C++ where no call shows its sign, and the roundings and choices of
/// whole numbers they are made of (#4458). Every module is run by the interpreter before and after. The C++ is compiled
/// and run in <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppUnsignedResultTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _y = L("y", IrType.F64);
  private static readonly IrLocal _r = L("r", IrType.F64);
  private static readonly IrLocal _t = L("t", IrType.F64);

  private static readonly int[] _arguments = [int.MinValue, -257, -256, -255, -8, -1, 0, 1, 7, 255, 256, int.MaxValue];

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrIntrinsic Word(IrExpr value) => new(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrIntrinsic Of(IrIntrinsicOp op, IrExpr value) => new(op, IrType.F64, [value]);

  private static IrBinary Mod(IrExpr left, double right) => Bin(IrBinaryOp.Remainder, left, F64(right));

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrCall Call(string name) => new(name, IrType.F64, [R(_n)]);

  /// <summary>Whether the zero a float is has a sign, which only a quotient tells.</summary>
  private static IrConditional Sign(IrExpr value) => new(Less(Bin(IrBinaryOp.Divide, F64(1), value), F64(0)), I(-1), I(1));

  private static IrFunction Own(string name, params IrStmt[] body) => Function(name, IrType.F64, [_n], body) with { IsPublic = false };

  /// <summary><c>OpCodes.Byte</c> of the Cipher corpus: <c>const r = Math.trunc(n) % 256; return r &lt; 0 ? r + 256 : r</c>.</summary>
  private static IrFunction Byte(IrIntrinsicOp op = IrIntrinsicOp.Truncate)
    => Own("g", new IrDeclare(_r, Mod(Of(op, Float(R(_n))), 256)), new IrReturn(new IrConditional(Less(R(_r), F64(0)), Bin(IrBinaryOp.Add, R(_r), F64(256)), R(_r))));

  private static IrModule Module(IrExpr value, params IrFunction[] others) => Of([new IrReturn(value)], others);

  private static IrModule Of(IrStmt[] body, params IrFunction[] others) => new("M", [Function("f", IrType.I32, [_n, _y], body), .. others]);

  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument), IrValue.Of(2.5)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  private static IrModule Lowered(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = CppWholeNumbers.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var argument in _arguments)
      Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");
    return lowered;
  }

  /// <summary>The functions but <c>f</c> with what they return.</summary>
  private static string Results(IrModule module) => string.Join("; ", Lowered(module).Functions.Skip(1).Select(function => $"{function.Name} {function.ReturnType}"));

  private static bool HasFloat(IrModule module) => module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node.Type == IrType.F64));

  [TestCase(IrIntrinsicOp.Truncate)]
  [TestCase(IrIntrinsicOp.Floor)]
  public void TheByteOfACipher_IsComputedWithIntegers(IrIntrinsicOp op) {
    var module = Module(Word(Call("g")), Byte(op));
    Assert.That(Results(module), Is.EqualTo("g i32"));
    Assert.That(HasFloat(Lowered(module)), Is.False);
  }

  /// <summary>In each side what the condition says of the variable holds: the byte is one of 0 to 255, which a <c>u8</c> holds without a test.</summary>
  [Test]
  public void AChoice_KnowsWhatItsConditionSays() {
    var module = Module(new IrConvert(IrType.I32, new IrConvert(IrType.U8, Call("g"), IrConversion.Trap)), Byte());
    Assert.That(IrTree.Nodes(Lowered(module).Functions[0].Body).OfType<IrConvert>().Any(conversion => conversion.Contract == IrConversion.Trap), Is.False);
    var late = Own("g", new IrReturn(Bin(IrBinaryOp.Add, Call("h"), F64(1))));
    var other = Module(new IrConvert(IrType.I32, new IrConvert(IrType.U8, Call("g"), IrConversion.Trap)), late, Byte() with { Name = "h" });
    Assert.That(Results(other), Is.EqualTo("g i32; h i32"));
    Assert.That(IrTree.Nodes(Lowered(other).Functions[0].Body).OfType<IrConvert>().Any(conversion => conversion.Contract == IrConversion.Trap), Is.True, "256 is no byte");
  }

  [TestCase(IrBinaryOp.Less)]
  [TestCase(IrBinaryOp.LessOrEqual)]
  [TestCase(IrBinaryOp.Greater)]
  [TestCase(IrBinaryOp.GreaterOrEqual)]
  [TestCase(IrBinaryOp.Equal)]
  [TestCase(IrBinaryOp.NotEqual)]
  public void AChoiceByAnyComparison_KeepsItsValues(IrBinaryOp op) {
    var g = Own("g", new IrDeclare(_r, Mod(Float(R(_n)), 256)), new IrReturn(new IrConditional(Bin(op, R(_r), F64(7)), Bin(IrBinaryOp.Subtract, R(_r), F64(7)), Bin(IrBinaryOp.Multiply, R(_r), F64(3)))));
    Assert.That(Results(Module(Word(Call("g")), g)), Is.EqualTo("g i32"));
  }

  [TestCase(int.MaxValue, "i32")]
  [TestCase(int.MaxValue + 1.0, "i64")]
  [TestCase(9007199254740991.0, "i64")]
  [TestCase(9007199254740992.0, "f64")]
  [TestCase(0.5, "f64")]
  [TestCase(double.NaN, "f64")]
  [TestCase(-0.0, "i32")]
  public void TheSidesOfAChoice_GiveTheType(double value, string type) => Assert.Multiple(() => {
    var small = Float(Bin(IrBinaryOp.And, R(_n), I(7)));
    Assert.That(Results(Module(Word(Call("g")), Own("g", new IrReturn(new IrConditional(Less(R(_n), I(3)), F64(value), small))))), Is.EqualTo($"g {type}"));
    Assert.That(Results(Module(Word(Call("g")), Own("g", new IrReturn(new IrConditional(Less(R(_n), I(3)), small, F64(value)))))), Is.EqualTo($"g {type}"));
  });

  /// <summary>A partial result that does not fit an <c>i32</c> is computed in an <c>i64</c>, inside a rounding and a choice too.</summary>
  [Test]
  public void APartialResult_GivesTheTypeOfTheTree() {
    IrExpr Wide(IrExpr value) => Mod(Bin(IrBinaryOp.Multiply, value, F64(5)), 8);
    var g = Own("g", new IrReturn(new IrConditional(Less(R(_n), I(3)), Of(IrIntrinsicOp.Truncate, Wide(Float(R(_n)))), Of(IrIntrinsicOp.Floor, Wide(Float(R(_n)))))));
    Assert.That(Results(Module(Word(Call("g")), g)), Is.EqualTo("g i32"));
  }

  [Test]
  public void ARoundedFraction_StaysAFloat() => Assert.Multiple(() => {
    Assert.That(Results(Module(Word(Call("g")), Own("g", new IrReturn(Of(IrIntrinsicOp.Truncate, Bin(IrBinaryOp.Multiply, Float(R(_n)), F64(0.5))))))), Is.EqualTo("g f64"));
    Assert.That(Results(Module(Word(Call("g")), Own("g", new IrReturn(Of(IrIntrinsicOp.Ceiling, Float(R(_n))))))), Is.EqualTo("g f64"), "not looked at");
  });

  private static IEnumerable<TestCaseData> Blind() {
    static TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetName($"NoCallShowsTheZero_{name}");
    yield return Case("AConversion", Module(Index(Call("g")), Byte()));
    yield return Case("AComparison", Module(Bin(IrBinaryOp.Add, new IrConditional(Less(Call("g"), F64(5)), I(1), I(2)), Word(Call("g"))), Byte()));
    yield return Case("AVariable", Of([new IrDeclare(_t, Call("g")), new IrReturn(Word(Bin(IrBinaryOp.Multiply, R(_t), F64(-3))))], Byte()));
    yield return Case("AValueNobodyReads", Of([new IrExprStmt(Call("g")), new IrReturn(Word(Call("g")))], Byte()));
    yield return Case("AnotherResult", Module(Word(Call("h")), Own("h", new IrReturn(Bin(IrBinaryOp.Multiply, Call("g"), F64(2)))), Byte()));
  }

  [TestCaseSource(nameof(Blind))]
  public void AResult_IsAnInteger(IrModule module) => Assert.That(Lowered(module).Functions.Skip(1).Select(function => function.ReturnType), Is.All.EqualTo(IrType.I32));

  private static IEnumerable<TestCaseData> Seeing() {
    static TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetName($"ACallShowsTheZero_{name}");
    static IrBinary Both(IrExpr value) => Bin(IrBinaryOp.Add, value, Word(Call("g")));
    yield return Case("AQuotient", Module(Both(Sign(Call("g"))), Byte()));
    yield return Case("AVariable", Of([new IrDeclare(_t, Call("g")), new IrReturn(Both(Sign(R(_t))))], Byte()));
    yield return Case("AnotherResult", Module(Both(Sign(Call("h"))), Own("h", new IrReturn(Bin(IrBinaryOp.Multiply, Call("g"), F64(2)))), Byte()));
    yield return Case("AnArgument", Module(Both(new IrCall("s", IrType.I32, [Call("g")])), Function("s", IrType.I32, [_t], new IrReturn(Sign(R(_t)))) with { IsPublic = false }, Byte()));
    yield return Case("ACallerOfThePackage", Module(Word(Call("g")), Own("h", new IrReturn(Call("g"))) with { IsPublic = true }, Byte()));
    var inner = L("m", IrType.I32);
    var function = IrType.Function(new IrFunctionType([IrType.I32], IrType.F64));
    yield return Case("AFunctionValue", Module(Both(Sign(new IrInvoke(IrType.F64, new IrFunctionRef(function, "h"), [R(_n)]))), Own("h", new IrReturn(Call("g"))), Byte()));
    yield return Case("AClosure", Module(Both(Sign(new IrInvoke(IrType.F64, new IrLambda(function, [], [inner], [], Block(new IrReturn(new IrCall("h", IrType.F64, [R(inner)])))), [R(_n)]))), Own("h", new IrReturn(Call("g"))), Byte()));
  }

  [TestCaseSource(nameof(Seeing))]
  public void AResult_KeepsItsZero(IrModule module) => Assert.That(Lowered(module).Functions.Single(function => function.Name == "g").ReturnType, Is.EqualTo(IrType.F64));

  /// <summary>A caller of the package gets the float with its sign, the calls of the module take the integer.</summary>
  [Test]
  public void APublicFunction_KeepsItsZeroBesideTheCopy()
    => Assert.That(Results(Module(Word(Call("g")), Byte() with { IsPublic = true })), Is.EqualTo("g f64; g$whole i32"));

  /// <summary>Functions that return remainders, choices and roundings at random, read with and without the sign of a zero.</summary>
  [Test]
  public void RandomResults_KeepTheirValues() {
    var random = new Random(4458);
    var integers = 0;
    for (var number = 0; number < 300; ++number) {
      var count = random.Next(2, 5);
      IrExpr Tree(int self, int depth) => (depth == 0 ? random.Next(4) : random.Next(9)) switch {
        0 => F64(random.Next(-3, 9)),
        1 => Float(R(_n)),
        2 => random.Next(12) == 0 ? F64(-0.0) : R(_r),
        3 => self + 1 < count ? Call($"g{random.Next(self + 1, count)}") : R(_r),
        4 => Mod(Tree(self, depth - 1), random.Next(1, 9)),
        5 => new IrConditional(Bin(new[] { IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual, IrBinaryOp.Equal }[random.Next(5)], R(_r), Tree(self, depth - 1)), Tree(self, depth - 1), Tree(self, depth - 1)),
        6 => Of(random.Next(2) == 0 ? IrIntrinsicOp.Truncate : IrIntrinsicOp.Floor, Tree(self, depth - 1)),
        _ => Bin(new[] { IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply }[random.Next(3)], Tree(self, depth - 1), Tree(self, depth - 1))
      };
      IrFunction Made(int self) => Own($"g{self}", new IrDeclare(_r, Mod(Float(R(_n)), 16)), new IrAssign(_r, Mod(Tree(self, 1), 16)), new IrIf(Less(R(_r), Tree(self, 1)), Block(new IrReturn(Tree(self, 2))), null), new IrReturn(Tree(self, 2))) with { IsPublic = random.Next(4) == 0 };
      var second = Call("g1");
      var module = new IrModule("M", [Function("f", IrType.I32, [_n, _y], new IrReturn(Bin(IrBinaryOp.Xor, Word(Call("g0")), random.Next(2) == 0 ? Sign(second) : Word(second)))), .. Enumerable.Range(0, count).Select(Made)]);
      Assert.That(IrVerifier.Verify(module), Is.Empty, $"module {number}");
      var lowered = CppWholeNumbers.Run(module);
      Assert.That(IrVerifier.Verify(lowered), Is.Empty, $"module {number}");
      foreach (var argument in _arguments)
        Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"module {number}, f({argument})");

      integers += lowered.Functions.Skip(1).Count(function => function.ReturnType.IsInteger);
    }

    Assert.That(integers, Is.GreaterThan(200), "functions that return integers");
  }

}
