using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// The floating-point operations PowerBASIC has no function of: an infinity and a NaN read from their
/// bytes, the remainder, the minimum, the maximum, the sign, the roundings to the nearest integer and
/// the moves between a float and its bits, each by a helper the module carries only when it uses it.
/// </summary>
[TestFixture]
public sealed class PowerBasicFloatTests {

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrConst Float(IrType type, double value) => new(type, IrOperators.Bits(type, value));

  private static IrModule Returning(IrType returns, IReadOnlyList<IrLocal> parameters, IrExpr value)
    => new("M", [new IrFunction("F", true, returns, parameters, [], new IrBlock([new IrReturn(value)]))]);

  private static string Emitted(IrModule module, PowerBasicProfile? profile = null) {
    profile ??= PowerBasicProfile.Default;
    var problems = PowerBasicEmitter.Check(module, profile);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(module, profile, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content;
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)), Is.EqualTo(text));
    return text;
  }

  private static IrType TypeOf(string name) => name == "f32" ? IrType.F32 : IrType.F64;

  [TestCase("f64", double.PositiveInfinity, "F# = CVD(CHR$(0, 0, 0, 0, 0, 0, 240, 127))")]
  [TestCase("f64", double.NegativeInfinity, "F# = CVD(CHR$(0, 0, 0, 0, 0, 0, 240, 255))")]
  [TestCase("f64", double.NaN, "F# = CVD(CHR$(0, 0, 0, 0, 0, 0, 248, 255))")]
  [TestCase("f32", double.PositiveInfinity, "F! = CVS(CHR$(0, 0, 128, 127))")]
  [TestCase("f32", double.NaN, "F! = CVS(CHR$(0, 0, 192, 255))")]
  public void NonFiniteConstant_IsReadFromItsBytes(string typeName, double value, string expected) {
    var type = TypeOf(typeName);
    Assert.That(Emitted(Returning(type, [], Float(type, value))), Does.Contain(expected));
  }

  [Test]
  public void FiniteConstant_StaysALiteral()
    => Assert.That(Emitted(Returning(IrType.F64, [], Float(IrType.F64, double.MaxValue))), Does.Not.Contain("CVD"));

  [TestCase("f64", "PlyFmod#(a, b)")]
  [TestCase("f32", "PlyFmod#(a, b)")]
  public void Remainder_IsTheHelper_KeptInTheType(string typeName, string expected) {
    var type = TypeOf(typeName);
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    var text = Emitted(Returning(type, [a, b], new IrBinary(IrBinaryOp.Remainder, Ref(a), Ref(b))));
    Assert.That(text, Does.Contain(expected).And.Contain("FUNCTION PlyFmod#").And.Contain("FUNCTION PlyIsInf%").And.Contain("FUNCTION PlyIsNaN%"));
    Assert.That(text, Does.Not.Contain("FUNCTION PlyIsNeg%"));
  }

  [TestCase(IrIntrinsicOp.Min, "PlyMinF#(a, b)", new[] { "PlyMinF#", "PlyIsNaN%", "PlyIsNeg%" })]
  [TestCase(IrIntrinsicOp.Max, "PlyMaxF#(a, b)", new[] { "PlyMaxF#", "PlyIsNaN%", "PlyIsNeg%" })]
  public void MinimumAndMaximum_AreTheirHelpers(IrIntrinsicOp op, string expected, string[] helpers) {
    foreach (var type in new[] { IrType.F64, IrType.F32 }) {
      var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
      var text = Emitted(Returning(type, [a, b], new IrIntrinsic(op, type, [Ref(a), Ref(b)])));
      Assert.That(text, Does.Contain(expected));
      foreach (var helper in helpers)
        Assert.That(text, Does.Contain($"FUNCTION {helper}("));
      Assert.That(text, Does.Not.Contain("FUNCTION PlyFmod#").And.Not.Contain("FUNCTION PlyIsInf%"));
    }
  }

  [TestCase(IrIntrinsicOp.Min, "  IF b < tmp THEN")]
  [TestCase(IrIntrinsicOp.Max, "  IF b > tmp THEN")]
  public void MinimumAndMaximum_OfIntegers_AreAComparison(IrIntrinsicOp op, string expected) {
    var (a, b) = (new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [a, b], [], new IrBlock([new IrReturn(new IrIntrinsic(op, IrType.I32, [Ref(a), Ref(b)]))]))]);
    var legal = PowerBasicEmitter.Legalize(module, () => Polypiler.Cli.PrecomputedImplementations.Module, PowerBasicProfile.Default);
    var text = Emitted(legal);
    Assert.That(text, Does.Contain(expected));
    Assert.That(text, Does.Not.Contain("PlyMinF#").And.Not.Contain("PlyMaxF#"));
  }

  [Test]
  public void MinimumOfIntegers_HoldsAComputedSecondOperand() {
    var (a, b) = (new IrLocal("a", IrType.U32), new IrLocal("b", IrType.U32));
    var sum = new IrBinary(IrBinaryOp.And, Ref(b), new IrConst(IrType.U32, 7));
    var text = Emitted(Returning(IrType.U32, [a, b], new IrIntrinsic(IrIntrinsicOp.Min, IrType.U32, [Ref(a), sum])));
    Assert.That(text, Does.Contain("= b AND 7\n").IgnoreCase.Or.Contain("b AND 7"));
    Assert.That(text, Does.Match("IF \\w+ < \\w+ THEN"));
  }

  [TestCase(IrIntrinsicOp.RoundEven, "PlyRoundEven#(a)")]
  [TestCase(IrIntrinsicOp.RoundAway, "PlyRoundAway#(a)")]
  public void Rounding_IsItsHelper(IrIntrinsicOp op, string expected) {
    foreach (var type in new[] { IrType.F64, IrType.F32 }) {
      var a = new IrLocal("a", type);
      var text = Emitted(Returning(type, [a], new IrIntrinsic(op, type, [Ref(a)])));
      Assert.That(text, Does.Contain(expected).And.Contain("FUNCTION PlyIsNaN%(").And.Not.Contain("FUNCTION PlyIsNeg%("));
    }
  }

  /// <summary>#2832: ECMA-262's ToInt32 and ToUint32 of a number, by one helper each, ToInt32 reading the other's word.</summary>
  [TestCase(IrIntrinsicOp.ToUint32, "u32", "PlyToU32???(a)", false)]
  [TestCase(IrIntrinsicOp.ToInt32, "i32", "PlyToI32&(a)", true)]
  public void EcmaWord_IsItsHelper(IrIntrinsicOp op, string typeName, string expected, bool signed) {
    var a = new IrLocal("a", IrType.F64);
    var type = typeName == "u32" ? IrType.U32 : IrType.I32;
    var text = Emitted(Returning(type, [a], new IrIntrinsic(op, type, [Ref(a)])));
    Assert.That(text, Does.Contain(expected).And.Contain("FUNCTION PlyToU32???(").And.Contain("FUNCTION PlyIsNaN%(").And.Contain("FUNCTION PlyIsInf%("));
    Assert.That(text.Contains("FUNCTION PlyToI32&(", System.StringComparison.Ordinal), Is.EqualTo(signed));
  }

  /// <summary>#2832: ECMA-262's text of an integer is its digits, which STR$ writes after a space for the sign; a QWORD and a float stay refused.</summary>
  [TestCase("i32", "F$ = LTRIM$(STR$(a))")]
  [TestCase("i64", "AS QUAD)\n  F$ = LTRIM$(STR$(a))")]
  [TestCase("u8", "AS BYTE)\n  F$ = LTRIM$(STR$(a))")]
  public void EcmaTextOfAnInteger_IsItsTrimmedDigits(string typeName, string expected) {
    var a = new IrLocal("a", typeName switch { "i32" => IrType.I32, "i64" => IrType.I64, _ => IrType.U8 });
    Assert.That(Emitted(Returning(IrType.String, [a], new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [Ref(a)]))), Does.Contain(expected));
  }

  /// <summary>#2836: ECMA-262's text of a double is its helper, which expands the number's rounding interval in decimal digits.</summary>
  [Test]
  public void EcmaTextOfADouble_IsItsHelper() {
    var a = new IrLocal("a", IrType.F64);
    var text = Emitted(Returning(IrType.String, [a], new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [Ref(a)])));
    Assert.That(text, Does.Contain("F$ = PlyFmtD$(a)").And.Contain("FUNCTION PlyFmtD$(").And.Contain("FUNCTION PlyDecPow$(").And.Contain("FUNCTION PlyDecMul$("));
    Assert.That(text, Does.Contain("MID$(r, i, 4) = MKL$("));
  }

  [TestCase("u64")]
  public void EcmaTextOfAQword_IsRefusedByName(string typeName) {
    var a = new IrLocal("a", IrType.U64);
    var problems = PowerBasicEmitter.Check(Returning(IrType.String, [a], new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [Ref(a)])), PowerBasicProfile.Default);
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains("'FormatEcma'"));
  }

  [TestCase("f64")]
  [TestCase("f32")]
  public void Sign_IsItsHelper_WhichRaisesTheErrorOfAnInvalidOperation(string typeName) {
    var a = new IrLocal("a", TypeOf(typeName));
    var text = Emitted(Returning(IrType.I32, [a], new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [Ref(a)])));
    Assert.That(text, Does.Contain("F& = PlySignF&(a)").And.Contain($"ERROR {PowerBasicEmitter.ErrorNumbers[IrTrap.InvalidOperation]}"));
    Assert.That(PowerBasicEmitter.ErrorNumbers[IrTrap.InvalidOperation], Is.EqualTo(202));
  }

  [Test]
  public void FloatBits_OfASingle_IsCvlOfItsBytes() {
    var a = new IrLocal("a", IrType.F32);
    Assert.That(Emitted(Returning(IrType.I32, [a], new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I32, [Ref(a)]))), Does.Contain("F& = CVL(MKS$(a))"));
  }

  [Test]
  public void FloatBits_OfADouble_JoinsItsHalves() {
    var a = new IrLocal("a", IrType.F64);
    var text = Emitted(Returning(IrType.I64, [a], new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [Ref(a)])));
    Assert.That(text, Does.Contain("PlyBitsD&&(a)").And.Contain("FUNCTION PlyJoin&&("));
  }

  [Test]
  public void FloatBits_OfADouble_IsItsHelper_OnPb36_Too() {
    var a = new IrLocal("a", IrType.F64);
    var module = Returning(IrType.I64, [a], new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [Ref(a)]));
    Assert.That(PowerBasicEmitter.Check(module, PowerBasicProfile.Pb36), Is.Empty);
    Assert.That(Emitted(module, PowerBasicProfile.Pb36), Does.Contain("F&& = PlyBitsD&&(a)"));
  }

  [Test]
  public void BitsFloat_OfAWord_IsCvsOfItsBytes() {
    var a = new IrLocal("a", IrType.I32);
    Assert.That(Emitted(Returning(IrType.F32, [a], new IrIntrinsic(IrIntrinsicOp.BitsFloat, IrType.F32, [Ref(a)]))), Does.Contain("F! = CVS(MKL$(a))"));
  }

  [Test]
  public void BitsFloat_OfALong_IsCvdOfItsHalves() {
    var a = new IrLocal("a", IrType.I64);
    var text = Emitted(Returning(IrType.F64, [a], new IrIntrinsic(IrIntrinsicOp.BitsFloat, IrType.F64, [Ref(a)])));
    Assert.That(text, Does.Contain("F# = PlyFromBits#(a)").And.Contain("FUNCTION PlyHi???(").And.Contain("FUNCTION PlyLo???("));
  }

  [Test]
  public void AModuleWithoutFloatOperations_CarriesNoneOfTheirHelpers() {
    var a = new IrLocal("a", IrType.F64);
    var text = Emitted(Returning(IrType.F64, [a], new IrBinary(IrBinaryOp.Multiply, Ref(a), Float(IrType.F64, 2))));
    Assert.That(text, Does.Not.Contain("PlyIsNaN%").And.Not.Contain("PlyFmod#").And.Not.Contain("PlyMulD#"));
  }

  [TestCase(IrBinaryOp.Less, "F% = PlyLtF%(a, b)", "PlyLtF%")]
  [TestCase(IrBinaryOp.LessOrEqual, "F% = PlyLeF%(a, b)", "PlyLeF%")]
  [TestCase(IrBinaryOp.Greater, "F% = PlyLtF%(b, a)", "PlyLtF%")]
  [TestCase(IrBinaryOp.GreaterOrEqual, "F% = PlyLeF%(b, a)", "PlyLeF%")]
  [TestCase(IrBinaryOp.Equal, "F% = PlyEqF%(a, b)", "PlyEqF%")]
  [TestCase(IrBinaryOp.NotEqual, "F% = NOT PlyEqF%(a, b)", "PlyEqF%")]
  public void AComparisonOfFloats_ThatMayBeNaNs_IsItsHelper(IrBinaryOp op, string expected, string helper) {
    foreach (var type in new[] { IrType.F64, IrType.F32 }) {
      var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
      var text = Emitted(Returning(IrType.Bool, [a, b], new IrBinary(op, Ref(a), Ref(b))));
      Assert.That(text, Does.Contain(expected).And.Contain($"FUNCTION {helper}(").And.Contain("FUNCTION PlyIsNaN%("));
    }
  }

  [TestCase(double.NaN, "F% = PlyLtF%(a, CVD(CHR$(0, 0, 0, 0, 0, 0, 248, 255)))")]
  [TestCase(2.5, "F% = PlyLtF%(a, 2.5")]
  public void AComparisonWithAConstant_IsItsHelper_WhileTheOtherSideMayBeANaN(double constant, string expected) {
    var a = new IrLocal("a", IrType.F64);
    var text = Emitted(Returning(IrType.Bool, [a], new IrBinary(IrBinaryOp.Less, Ref(a), Float(IrType.F64, constant))));
    Assert.That(text, Does.Contain(expected));
  }

  [Test]
  public void AComparisonOfNumbersThatAreNeverNaNs_IsTheOperator() {
    var i = new IrLocal("i", IrType.I32);
    var widened = new IrConvert(IrType.F64, Ref(i), IrConversion.Wrap);
    var text = Emitted(Returning(IrType.Bool, [i], new IrBinary(IrBinaryOp.Less, widened, Float(IrType.F64, 2.5))));
    Assert.That(text, Does.Not.Contain("PlyLtF%").And.Contain(" < 2.5"));
    var single = Emitted(Returning(IrType.Bool, [i],
      new IrBinary(IrBinaryOp.Equal, new IrConvert(IrType.F32, Ref(i), IrConversion.Wrap), Float(IrType.F32, 1))));
    Assert.That(single, Does.Not.Contain("PlyEqF%"));
  }
}
