using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Tests.Float.Support;

namespace Polypiler.Tests.Float;

/// <summary>
/// The legalization replaces the floating-point operations a target lacks by calls of their portable
/// implementations, copied into the module under fresh names with everything they need, and the result
/// computes the same bits as the intrinsics.
/// </summary>
[TestFixture]
public sealed class FloatLegalizationTests {

  private static readonly IrLocal _x = new("x", IrType.F64);
  private static readonly IrLocal _y = new("y", IrType.F32);

  /// <summary><c>F(x, y)</c> returns <c>Exp(x) + (double)Hypot(y, y)</c>; a constant and a function of the module are named as helpers would be.</summary>
  private static IrModule Module() {
    var exp = new IrIntrinsic(IrIntrinsicOp.Exp, IrType.F64, [new IrLocalRef(_x)]);
    var hypot = new IrIntrinsic(IrIntrinsicOp.Hypot, IrType.F32, [new IrLocalRef(_y), new IrLocalRef(_y)]);
    var body = new IrReturn(new IrBinary(IrBinaryOp.Add, exp, new IrConvert(IrType.F64, hypot)));
    return new IrModule("M", [
      new IrFunction("F", true, IrType.F64, [_x, _y], [], new IrBlock([body])),
      new IrFunction("FloatExp", false, IrType.F64, [_x], [], new IrBlock([new IrReturn(new IrLocalRef(_x))]))
    ], [new IrModuleConst("FloatExpTable", IrType.F64, [0])]);
  }

  [Test]
  public void EveryOperationTheTargetLacks_BecomesACallOfItsImplementation() {
    var lowered = FloatLegalization.Lower(Module(), FloatImplementations.Module, _ => false);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    var names = lowered.Functions.Select(function => function.Name).ToList();
    Assert.That(names, Does.Contain("FloatExp_").And.Contain("FloatHypotF"), "a name the module has is not taken twice");
    Assert.That(lowered.Functions.Skip(2).All(function => !function.IsPublic), Is.True);
    Assert.That(lowered.Constants.Select(constant => constant.Name), Is.Unique);

    foreach (var (x, y) in new[] { (0.5, 3.0f), (-700.0, 4.0f), (double.NaN, float.PositiveInfinity) }) {
      var expected = FloatOperations.Exp(x) + FloatOperations.HypotF(y, y);
      var actual = (double)IrInterpreter.Call(lowered, "F", [x, y])!;
      Assert.That(BitConverter.DoubleToInt64Bits(actual), Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)));
    }
  }

  [Test]
  public void OperationsTheTargetHas_AreLeftAlone() {
    var module = Module();
    Assert.That(FloatLegalization.Lower(module, FloatImplementations.Module, _ => true), Is.SameAs(module));
  }

  [Test]
  public void ImplementationsOfAnImplementation_AreLegalizedAsWell() {
    // Sin of double calls the fused multiply-add; a target without it gets the implementation of that, too.
    var x = new IrLocal("x", IrType.F64);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.F64, [x], [], new IrBlock([
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.Sin, IrType.F64, [new IrLocalRef(x)]))
    ]))]);
    var lowered = FloatLegalization.Lower(module, FloatImplementations.Module, _ => false);
    Assert.That(lowered.Functions.Select(function => function.Name), Does.Contain("FloatFusedMultiplyAdd"));
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(IrInterpreter.Call(lowered, "F", [1.0]), Is.EqualTo(FloatOperations.Sin(1.0)));
  }

  [Test]
  public void OperationsThatTrap_AndIntegerOperations_StayIntrinsics() {
    var x = new IrLocal("x", IrType.F64);
    var n = new IrLocal("n", IrType.U32);
    var clamp = new IrIntrinsic(IrIntrinsicOp.Clamp, IrType.F64, [new IrLocalRef(x), new IrLocalRef(x), new IrLocalRef(x)]);
    var log = new IrIntrinsic(IrIntrinsicOp.Log2, IrType.I32, [new IrLocalRef(n)]);
    Assert.That(FloatLegalization.IsReplaceable(clamp), Is.False);
    Assert.That(FloatLegalization.IsReplaceable(log), Is.False);
    Assert.That(FloatLegalization.IsReplaceable(new IrIntrinsic(IrIntrinsicOp.Sqrt, IrType.F64, [new IrLocalRef(x)])), Is.False, "an operation every target has");
    Assert.That(FloatLegalization.IsReplaceable(new IrIntrinsic(IrIntrinsicOp.CopySign, IrType.F64, [new IrLocalRef(x), new IrLocalRef(x)])), Is.True);
  }

  [Test]
  public void AMissingImplementation_IsReported() {
    var empty = new IrModule("FloatOperations", []);
    Assert.That(() => FloatLegalization.Lower(Module(), empty, _ => false), Throws.ArgumentException.With.Message.Contains("'Exp'"));
  }

  [Test]
  public void EveryStatementAndExpression_IsCarriedThrough() {
    var x = new IrLocal("x", IrType.F64);
    var i = new IrLocal("i", IrType.I32);
    var a = new IrLocal("a", IrType.Array(IrType.F64));
    var sin = new IrIntrinsic(IrIntrinsicOp.Sin, IrType.F64, [new IrLocalRef(x)]);
    var body = new IrBlock([
      new IrDeclare(i, new IrConst(IrType.I32, 0)),
      new IrDeclare(a, new IrNewArray(IrType.Array(IrType.F64), new IrConst(IrType.I32, 2))),
      new IrStore(new IrLocalRef(a), new IrLocalRef(i), sin),
      new IrAssign(x, new IrUnary(IrUnaryOp.Negate, new IrArrayLoad(new IrLocalRef(a), new IrConst(IrType.I32, 0)))),
      new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(x), sin), new IrBlock([new IrExprStmt(new IrStep(new IrLocalRef(i), true, false, false))]), null),
      new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(x), sin), new IrBlock([]), new IrBlock([new IrExprStmt(sin)])),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), new IrArrayLength(new IrLocalRef(a))), new IrBlock([new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), new IrConst(IrType.I32, 1))), new IrContinue()])),
      new IrDoWhile(new IrBlock([]), new IrBinary(IrBinaryOp.Equal, sin, new IrConvert(IrType.F64, new IrLocalRef(i)))),
      new IrFor(new IrConst(IrType.Bool, 0), new IrBlock([]), new IrBlock([])),
      new IrSwitch(new IrLocalRef(i), [new IrSwitchSection([1], true, new IrBlock([new IrAssign(x, new IrConditional(new IrConst(IrType.Bool, 1), sin, sin))]))]),
      new IrReturn(null)
    ]);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [x], [i, a], body)]);
    var lowered = FloatLegalization.Lower(module, FloatImplementations.Module, _ => false);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    var text = lowered.Functions[0].Body.ToString();
    Assert.That(lowered.Functions[0].Body.Statements, Has.Count.EqualTo(body.Statements.Count));
    Assert.That(IrInterpreter.Call(lowered, "F", [0.5]), Is.Null);
    Assert.That(text, Is.Not.Empty);
  }

  /// <summary><c>F(y)</c> returns the power <paramref name="op"/> of the constant <paramref name="base"/> to <c>y</c>, in the type given.</summary>
  private static IrModule Power(IrIntrinsicOp op, IrType type, double @base) {
    var y = new IrLocal("y", type);
    var power = new IrIntrinsic(op, type, [new IrConst(type, IrOperators.Bits(type, @base)), new IrLocalRef(y)]);
    return new IrModule("M", [new IrFunction("F", true, type, [y], [], new IrBlock([new IrReturn(power)]))]);
  }

  private static readonly double[] _exponents = [
    -1075.0, -1074.0, -1073.0, -1022.0, -3.0, -0.0, 0.0, 0.5, 7.0, 7.25, -1074.5, 1023.0, 1023.5, 1024.0,
    double.NaN, double.PositiveInfinity, double.NegativeInfinity
  ];

  /// <summary>
  /// Happy path, boundaries and special cases of #3180: a power of the constant 2 becomes a call of
  /// <c>Exp2</c>, with no <c>pow</c> left, and gives the bits of the power for an integral exponent
  /// from the least subnormal to the largest normal power and just outside, for fractions, NaN and
  /// the infinities, in ECMA-262's exponentiation and in IEEE 754's.
  /// </summary>
  [TestCase(IrIntrinsicOp.Pow), TestCase(IrIntrinsicOp.PowEcma)]
  public void APowerOfTwo_BecomesExp2(IrIntrinsicOp op) {
    var lowered = FloatLegalization.Lower(Power(op, IrType.F64, 2.0), FloatImplementations.Module, _ => false);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    var names = lowered.Functions.Select(function => function.Name).ToList();
    Assert.That(names, Does.Contain("FloatExp2"));
    Assert.That(names.Where(name => name.StartsWith("FloatPow", StringComparison.Ordinal)), Is.Empty);
    foreach (var y in _exponents) {
      var expected = op == IrIntrinsicOp.Pow ? FloatOperations.Pow(2.0, y) : FloatOperations.PowEcma(2.0, y);
      Assert.That(BitConverter.DoubleToInt64Bits((double)IrInterpreter.Call(lowered, "F", [y])!), Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)), $"2^{y}");
    }
  }

  /// <summary>The equivalence class of binary32: <c>pow(2f, y)</c> becomes <c>Exp2F</c> and keeps its bits.</summary>
  [Test]
  public void APowerOfTwoInSingle_BecomesExp2F() {
    var lowered = FloatLegalization.Lower(Power(IrIntrinsicOp.Pow, IrType.F32, 2.0), FloatImplementations.Module, _ => false);
    Assert.That(lowered.Functions.Select(function => function.Name), Does.Contain("FloatExp2F").And.No.Member("FloatPowF"));
    foreach (var y in new[] { -150.0f, -149.0f, -126.0f, 0.5f, 3.0f, 127.0f, 128.0f, float.NaN, float.NegativeInfinity }) {
      var actual = (float)IrInterpreter.Call(lowered, "F", [y])!;
      Assert.That(BitConverter.SingleToInt32Bits(actual), Is.EqualTo(BitConverter.SingleToInt32Bits(FloatOperations.PowF(2.0f, y))), $"2^{y}");
    }
  }

  /// <summary>A target that writes <c>Exp2</c> but not <c>pow</c> gets the intrinsic <c>Exp2</c>, no implementation.</summary>
  [Test]
  public void APowerOfTwo_OnATargetWithExp2_IsTheIntrinsic() {
    var lowered = FloatLegalization.Lower(Power(IrIntrinsicOp.PowEcma, IrType.F64, 2.0), FloatImplementations.Module, intrinsic => intrinsic.Op == IrIntrinsicOp.Exp2);
    Assert.That(lowered.Functions, Has.Count.EqualTo(1));
    var returned = (IrReturn)lowered.Functions[0].Body.Statements.Single();
    Assert.That(returned.Value, Is.TypeOf<IrIntrinsic>().With.Property(nameof(IrIntrinsic.Op)).EqualTo(IrIntrinsicOp.Exp2));
  }

  /// <summary>
  /// A target that writes <c>Pow</c> but not ECMA-262's power, as VBScript, gets the portable
  /// <c>Exp2</c> for <c>2 ** y</c>, not its own <c>Pow</c>: VBScript's <c>^</c> raises an error at
  /// <c>2 ^ 1024</c> where ECMA-262 gives an infinity.
  /// </summary>
  [Test]
  public void AnEcmaPowerOfTwo_OnATargetWithPowAlone_IsThePortableExp2() {
    var lowered = FloatLegalization.Lower(Power(IrIntrinsicOp.PowEcma, IrType.F64, 2.0), FloatImplementations.Module, intrinsic => intrinsic.Op == IrIntrinsicOp.Pow);
    var returned = (IrReturn)lowered.Functions[0].Body.Statements.Single();
    Assert.That(returned.Value, Is.TypeOf<IrCall>());
    Assert.That(lowered.Functions.Select(function => function.Name), Does.Contain("FloatExp2"));
    Assert.That(IrInterpreter.Call(lowered, "F", [1024.0]), Is.EqualTo(double.PositiveInfinity));
  }

  /// <summary>The cases where the rewrite must not fire: another base, a base that is not a constant, a target that writes the power.</summary>
  [Test]
  public void OtherPowers_KeepPow() {
    Assert.That(FloatLegalization.PowerOfTwo(new IrIntrinsic(IrIntrinsicOp.Pow, IrType.F64, [new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 3.0)), new IrLocalRef(_x)])), Is.Null);
    Assert.That(FloatLegalization.PowerOfTwo(new IrIntrinsic(IrIntrinsicOp.Pow, IrType.F64, [new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 2.0000000000000004)), new IrLocalRef(_x)])), Is.Null, "just above 2");
    Assert.That(FloatLegalization.PowerOfTwo(new IrIntrinsic(IrIntrinsicOp.Pow, IrType.F64, [new IrLocalRef(_x), new IrLocalRef(_x)])), Is.Null);
    Assert.That(FloatLegalization.PowerOfTwo(new IrIntrinsic(IrIntrinsicOp.Atan2, IrType.F64, [new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 2.0)), new IrLocalRef(_x)])), Is.Null);
    Assert.That(FloatLegalization.PowerOfTwo(new IrIntrinsic(IrIntrinsicOp.PowInteger, IrType.F64, [new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 2.0)), new IrConst(IrType.I32, 3)])), Is.Null);
    var three = FloatLegalization.Lower(Power(IrIntrinsicOp.Pow, IrType.F64, 3.0), FloatImplementations.Module, _ => false);
    Assert.That(three.Functions.Select(function => function.Name), Does.Contain("FloatPow").And.No.Member("FloatExp2"));
    var native = Power(IrIntrinsicOp.Pow, IrType.F64, 2.0);
    Assert.That(FloatLegalization.Lower(native, FloatImplementations.Module, intrinsic => intrinsic.Op == IrIntrinsicOp.Pow), Is.SameAs(native));
  }

}
