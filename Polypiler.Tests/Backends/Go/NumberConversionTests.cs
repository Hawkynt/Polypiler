using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Numbers that become an integer of any size on the way to another type (#4329), each run by the interpreter before and after.
/// The Go is built and run in <c>tests/features/lang/go/be-go-big-words.feature</c>, against the values of node.
/// </summary>
[TestFixture]
public sealed class NumberConversionTests {

  private static readonly IrLocal _x = L("x", IrType.F64), _n = L("n", IrType.I32), _u = L("u", IrType.U32), _w = L("w", IrType.I64);

  private static readonly double[] _numbers = [
    0, -0.0, 0.5, -0.5, 1.5, -1, -1.5, 127, 128, 255, 256, 2147483647, 2147483647.5, 2147483648, -2147483648.5, -2147483649, 4294967295, 4294967296, 9007199254740992,
    9223372036854774784d, 9223372036854775808d, 9223372036854777856d, -9223372036854775808d, -9223372036854777856d, 18446744073709549568d, 18446744073709551616d, 1e300, -1e300, double.NaN, double.PositiveInfinity, double.NegativeInfinity
  ];

  private static IrConvert Big(IrExpr value) => new(IrType.BigInt, value, value.Type.IsFloat ? IrConversion.Trap : IrConversion.Wrap);

  private static IrConvert Number(IrExpr integer) => new(IrType.F64, integer);

  private static object Called(IrModule module, object argument) {
    try {
      return IrInterpreter.Call(module, "f", [argument])!;
    } catch (IrTrapException trap) {
      return trap.Message;
    }
  }

  /// <summary>The function after the pass, with the results and the traps of before for some arguments.</summary>
  private static IrExpr Same(IrModule module, params object[] arguments) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var direct = GoNumberConversions.Run(module);
    Assert.That(IrVerifier.Verify(direct), Is.Empty);
    foreach (var argument in arguments)
      Assert.That(Called(direct, argument), Is.EqualTo(Called(module, argument)), $"f({argument})");
    return ((IrReturn)direct.Functions[0].Body.Statements[0]).Value!;
  }

  private static object[] Of(IrType type) => type == IrType.F64 ? [.. _numbers.Cast<object>()] : type == IrType.F32 ? [.. _numbers.Select(number => (object)(float)number)]
    : type == IrType.I32 ? [0, 1, -1, int.MinValue, int.MaxValue] : type == IrType.U32 ? [0u, 1u, uint.MaxValue] : [0L, -1L, 1L << 53, (1L << 53) + 1, long.MinValue, long.MaxValue];

  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  [TestCaseSource(nameof(_integers))]
  public void ACheckedInteger_IsConvertedAtOnce(IrType type) {
    foreach (var from in new[] { IrType.F64, IrType.F32 }) {
      var number = L("x", from);
      var direct = Same(Returning(type, [number], new IrConvert(type, Big(R(number)), IrConversion.Trap)), Of(from));
      Assert.That(direct, Is.EqualTo(new IrConvert(type, R(number), IrConversion.Trap)));
    }
  }

  [Test]
  public void AnIntegerOfAnySize_AndTheLowBitsOfOne_StayWhatTheyAre() {
    foreach (var value in new IrExpr[] { Big(R(_x)), new IrConvert(IrType.U64, Big(R(_x))), Bin(IrBinaryOp.Add, Big(R(_x)), new IrBigConst(1)), new IrConvert(IrType.F64, Big(R(_x))) }) {
      var module = Returning(value.Type, [_x], value);
      Assert.That(GoNumberConversions.Run(module), Is.SameAs(module));
    }
  }

  private static IrExpr Wide(IrExpr value) => new IrConvert(IrType.I64, value);

  /// <summary>An integer that became a number: which of them the number holds for certain.</summary>
  private static readonly TestCaseData[] _held = [
    new TestCaseData(_n, R(_n), true).SetArgDisplayNames("i32"),
    new TestCaseData(_u, R(_u), true).SetArgDisplayNames("u32"),
    new TestCaseData(_u, Wide(R(_u)), true).SetArgDisplayNames("u32 in 64 bits"),
    new TestCaseData(_n, Bin(IrBinaryOp.Add, Wide(R(_n)), C(IrType.I64, 1)), true).SetArgDisplayNames("sum"),
    new TestCaseData(_n, Bin(IrBinaryOp.Subtract, C(IrType.I64, -128), Wide(R(_n))), true).SetArgDisplayNames("difference"),
    new TestCaseData(_u, Bin(IrBinaryOp.Multiply, Wide(R(_u)), C(IrType.I64, 1 << 21)), true).SetArgDisplayNames("product of 53 bits"),
    new TestCaseData(_u, Bin(IrBinaryOp.Multiply, Wide(R(_u)), C(IrType.I64, (1 << 21) + 1)), false).SetArgDisplayNames("product of more"),
    new TestCaseData(_n, Bin(IrBinaryOp.And, Wide(R(_n)), C(IrType.I64, 7)), false).SetArgDisplayNames("another operator"),
    new TestCaseData(_w, R(_w), false).SetArgDisplayNames("i64"),
    new TestCaseData(_w, Bin(IrBinaryOp.Add, R(_w), C(IrType.I64, 1)), false).SetArgDisplayNames("sum of an i64"),
    new TestCaseData(_n, new IrConvert(IrType.U64, R(_n)), false).SetArgDisplayNames("i32 as u64")
  ];

  [TestCaseSource(nameof(_held))]
  public void AnIntegerInANumber_IsConvertedItself(IrLocal parameter, IrExpr integer, bool isHeld) {
    var direct = Same(Returning(IrType.BigInt, [parameter], Big(Number(integer))), Of(parameter.Type));
    Assert.That(direct, Is.EqualTo(isHeld ? new IrConvert(IrType.BigInt, integer) : Big(Number(integer))));
  }

  /// <summary>A module whose function <c>f</c> asks <c>whole</c>, which throws where a number has a fraction.</summary>
  private static IrModule Asking(IrType type, IrLocal parameter, IrExpr argument, Func<IrExpr, IrExpr> then, bool isTest = true) {
    var number = L("v", type);
    IrExpr whole = type == IrType.F64 ? R(number) : Number(R(number));
    var result = isTest ? R(number) : (IrExpr)Bin(IrBinaryOp.Add, R(number), R(number));
    var call = new IrCall("whole", type, [argument]);
    return new("M", [Function("f", then(call).Type, [parameter], new IrReturn(then(call))), Function("whole", type, [number], isTest
      ? [new IrIf(Bin(IrBinaryOp.NotEqual, new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [whole]), whole), Block(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArgumentException), IrExceptionClass.Constructor(IrExceptionClass.ArgumentException, 1), [new IrStrConst("fraction")]))), null), new IrReturn(result)]
      : [new IrReturn(result)])]);
  }

  [Test]
  public void ANumberKnownForAnInteger_IsNotAsked() {
    Assert.That(Same(Asking(IrType.I32, _n, R(_n), call => call), Of(IrType.I32)), Is.EqualTo(R(_n)));
    Assert.That(Same(Asking(IrType.I32, _n, R(_n), call => Big(Number(call))), Of(IrType.I32)), Is.EqualTo(Big(R(_n))));
    Assert.That(Same(Asking(IrType.F64, _n, Number(R(_n)), Big), Of(IrType.I32)), Is.EqualTo(Big(R(_n))));
  }

  [Test]
  public void AnyOtherNumber_AndAnyOtherFunction_IsAsked() {
    foreach (var module in new[] { Asking(IrType.F64, _x, R(_x), call => call), Asking(IrType.F64, _w, Number(R(_w)), call => call), Asking(IrType.I32, _n, R(_n), call => call, isTest: false) }) {
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      Assert.That(GoNumberConversions.Run(module), Is.SameAs(module));
    }
  }

  /// <summary>A function of the program that is called stays called, whatever little it does.</summary>
  [Test]
  public void AFunctionThatOnlyReturnsItsArgument_IsCalled() {
    var number = L("v", IrType.I32);
    IrModule module = new("M", [Returning(IrType.I32, [_n], new IrCall("same", IrType.I32, [R(_n)])).Functions[0], Function("same", IrType.I32, [number], new IrReturn(R(number)))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(GoNumberConversions.Run(module), Is.SameAs(module));
  }

  [Test]
  public void NoModule_Throws() => Assert.That(() => GoNumberConversions.Run(null!), Throws.ArgumentNullException);

}
