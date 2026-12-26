using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The clamp of floating-point numbers (#3663) and the equality and the order of a generic definition (#3664) in
/// Go. <c>be-go-value-operations.feature</c> compares what the packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class ValueOperationTests {

  private static readonly IrLocal _x = L("x", IrType.F64);

  private static string Clamped(double low, double high, string? profile = null)
    => Body(IrType.F64, [_x], new IrIntrinsic(IrIntrinsicOp.Clamp, IrType.F64, [R(_x), F64(low), F64(high)]), profile);

  /// <summary>The line of <c>f(a, b)</c> that returns a value made of the two.</summary>
  private static string Returned(IrType type, System.Func<IrExpr, IrExpr, IrExpr> value, string? profile = null) {
    var (a, b) = (L("a", type), L("b", type));
    var result = value(R(a), R(b));
    var module = Returning(result.Type, [a, b], result);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return Emit(module, profile).Split("return ")[1].Split('\n')[0];
  }

  [TestCase(-1.0, 1.0, "min(max(x, -1.0), 1.0)")]
  [TestCase(1.0, 1.0, "min(max(x, 1.0), 1.0)")]
  [TestCase(double.NegativeInfinity, 2.5, "min(max(x, math.Inf(-1)), 2.5)")]
  public void AClampBetweenConstantsInOrder_IsMinAndMax(double low, double high, string expected)
    => Assert.That(Clamped(low, high), Does.Contain("return " + expected + "\n"));

  [TestCase(0.0, 1.0, "plyClampFloat64(x, 0.0, 1.0)", TestName = "a bound of zero: max(-0.0, 0.0) is 0.0")]
  [TestCase(-1.0, 0.0, "plyClampFloat64(x, -1.0, 0.0)", TestName = "an upper bound of zero")]
  [TestCase(double.NaN, 1.0, "plyClampFloat64(x, math.Float64frombits(0xFFF8000000000000), 1.0)", TestName = "a lower bound that is a NaN")]
  [TestCase(1.0, double.NaN, "plyClampFloat64(x, 1.0, math.Float64frombits(0xFFF8000000000000))", TestName = "an upper bound that is a NaN")]
  [TestCase(2.0, 1.0, "plyClampFloat64(x, 2.0, 1.0)", TestName = "crossed bounds, which trap")]
  public void AClampGosMinAndMaxDoNotCompute_IsTheHelper(double low, double high, string expected)
    => Assert.That(Clamped(low, high), Does.Contain("return " + expected + "\n"));

  [TestCase("go1.20", "plyClampFloat64(x, -1.0, 1.0)"), TestCase("go1.21", "min(max(x, -1.0), 1.0)")]
  public void MinAndMax_AreWrittenWhereTheProfileHasThem(string profile, string expected)
    => Assert.That(Clamped(-1, 1, profile), Does.Contain("return " + expected + "\n"));

  [Test]
  public void AClampOfSingles_BetweenVariables_IsTheHelperOfItsType() {
    var (x, low) = (L("x", IrType.F32), L("low", IrType.F32));
    var text = Body(IrType.F32, [x, low], new IrIntrinsic(IrIntrinsicOp.Clamp, IrType.F32, [R(x), R(low), F32(0.5f)]));
    Assert.That(text, Does.Contain("return plyClampFloat32(x, low, 0.5)\n").And.Contain("func plyClampFloat32(x, low, high float32) float32 {"));
  }

  [Test]
  public void AClampBetweenAConstantAndAVariable_IsTheHelper() {
    var high = L("high", IrType.F64);
    Assert.That(Body(IrType.F64, [_x, high], new IrIntrinsic(IrIntrinsicOp.Clamp, IrType.F64, [R(_x), F64(-1), R(high)])), Does.Contain("return plyClampFloat64(x, -1.0, high)\n"));
  }

  [Test]
  public void TheEquality_IsGos_ButForFloatingPointNumbers() => Assert.Multiple(() => {
    Assert.That(Returned(IrType.I64, (a, b) => new IrGenericEquals(a, b)), Is.EqualTo("a == b"));
    Assert.That(Returned(IrType.Bool, (a, b) => new IrGenericEquals(a, b)), Is.EqualTo("a == b"));
    Assert.That(Returned(IrType.F64, (a, b) => new IrGenericEquals(a, b)), Is.EqualTo("plyEqualFloat64(a, b)"));
    Assert.That(Returned(IrType.F32, (a, b) => new IrGenericEquals(a, b)), Is.EqualTo("plyEqualFloat64(float64(a), float64(b))"));
    Assert.That(Returned(IrType.F64, (a, _) => new IrGenericEquals(a, F64(1.5))), Is.EqualTo("a == 1.5"));
    Assert.That(Returned(IrType.F64, (_, b) => new IrGenericEquals(F64(1.5), b)), Is.EqualTo("1.5 == b"));
    Assert.That(Returned(IrType.F64, (a, _) => new IrGenericEquals(a, F64(double.NaN))), Is.EqualTo("plyEqualFloat64(a, math.Float64frombits(0xFFF8000000000000))"));
  });

  private static IrClassType Class(string name, bool isRecord, params IrField[] fields) {
    var type = new IrClassType(name) { IsRecord = isRecord };
    type.Define(fields);
    type.DefineMembers([], [], [], []);
    return type;
  }

  private static IrModule Comparing(IrType type, params IrTypeDeclaration[] types) {
    var (a, b) = (L("a", type), L("b", type));
    return Returning(IrType.Bool, [a, b], new IrGenericEquals(R(a), R(b))) with { Types = types };
  }

  [Test]
  public void TheEqualityOfObjects_IsTheirIdentity_OfARecordThatOfItsFields() {
    var node = Class("Node", false, new IrField("n", IrType.I32, false));
    var step = Class("Step", true, new IrField("items", IrType.Array(IrType.I32), false));
    Assert.Multiple(() => {
      Assert.That(Emit(Comparing(IrType.Object(node), node)), Does.Contain("return a == b\n"));
      Assert.That(Emit(Comparing(IrType.Object(step), step)), Does.Contain("return plyEqualStep(a, b)\n").And.Contain("plySameInt32s(a.Items, b.Items)"));
    });
  }

  [Test]
  public void TheEqualityByValue_OfAnInterfaceARecordImplements_IsRefused() {
    var contract = new IrInterfaceType("IStep");
    contract.DefineMembers([], [], []);
    var step = new IrClassType("Step") { IsRecord = true };
    step.Define([]);
    step.Inherit(null, [contract]);
    step.DefineMembers([], [], [], []);
    var problems = GoEmitter.Check(Comparing(IrType.Object(contract), contract, step), GoProfile.Default);
    Assert.That(problems.Select(problem => problem.Code), Is.EqualTo(new[] { GoEmitter.Inexpressible }));
  }

  [TestCase("i8", "int32(a) - int32(b)"), TestCase("u16", "int32(a) - int32(b)")]
  [TestCase("i32", "int32(cmp.Compare(a, b))"), TestCase("u64", "int32(cmp.Compare(a, b))")]
  [TestCase("f32", "int32(cmp.Compare(a, b))"), TestCase("f64", "int32(cmp.Compare(a, b))")]
  [TestCase("bool", "plyCompareBool(a, b)")]
  public void TheOrder_IsTheDifferenceOfNarrowIntegers_AndCmpOfTheOthers(string type, string expected)
    => Assert.That(Returned(Of(type), (a, b) => new IrGenericCompare(a, b)), Is.EqualTo(expected));

  [TestCase("i32", "plyCompareInt32(a, b)"), TestCase("u64", "plyCompareUint64(a, b)")]
  [TestCase("f64", "plyCompareFloat64(a, b)"), TestCase("f32", "plyCompareFloat64(float64(a), float64(b))")]
  public void TheOrder_IsAHelper_BeforeThePackageCmp(string type, string expected)
    => Assert.That(Returned(Of(type), (a, b) => new IrGenericCompare(a, b), "go1.20"), Is.EqualTo(expected));

  [Test]
  public void TheOrderOfAConstant_HasItsType()
    => Assert.That(Returned(IrType.F32, (_, b) => new IrGenericCompare(F32(2), b)), Is.EqualTo("int32(cmp.Compare(float32(2.0), b))"));

  [TestCase(IrBinaryOp.Less, "<", ">"), TestCase(IrBinaryOp.LessOrEqual, "<=", ">="), TestCase(IrBinaryOp.Greater, ">", "<")]
  [TestCase(IrBinaryOp.GreaterOrEqual, ">=", "<="), TestCase(IrBinaryOp.Equal, "==", "=="), TestCase(IrBinaryOp.NotEqual, "!=", "!=")]
  public void AnOrderComparedWithZero_IsTheComparison(IrBinaryOp op, string written, string mirrored) => Assert.Multiple(() => {
    Assert.That(Returned(IrType.I32, (a, b) => Bin(op, new IrGenericCompare(a, b), I(0))), Is.EqualTo($"a {written} b"));
    Assert.That(Returned(IrType.U8, (a, b) => Bin(op, I(0), new IrGenericCompare(a, b))), Is.EqualTo($"a {mirrored} b"));
    Assert.That(Returned(IrType.F64, (a, b) => Bin(op, new IrGenericCompare(a, b), I(0))), Is.EqualTo($"cmp.Compare(a, b) {written} 0"));
    Assert.That(Returned(IrType.F64, (a, b) => Bin(op, I(0), new IrGenericCompare(a, b)), "go1.20"), Is.EqualTo($"plyCompareFloat64(a, b) {mirrored} 0"));
  });

  [Test]
  public void AnOrderComparedWithAnotherNumber_OrComputedWith_IsANumber() => Assert.Multiple(() => {
    Assert.That(Returned(IrType.I32, (a, b) => Bin(IrBinaryOp.Equal, new IrGenericCompare(a, b), I(1))), Is.EqualTo("int32(cmp.Compare(a, b)) == 1"));
    Assert.That(Returned(IrType.I32, (a, b) => Bin(IrBinaryOp.Subtract, I(0), new IrGenericCompare(a, b))), Is.EqualTo("0 - int32(cmp.Compare(a, b))"));
    Assert.That(Returned(IrType.I32, (a, b) => Bin(IrBinaryOp.Xor, new IrGenericCompare(a, b), I(0))), Does.StartWith("int32(cmp.Compare(a, b))"));
  });

  [Test]
  public void AParameterNamedCmp_DoesNotHideThePackage() {
    var cmp = L("cmp", IrType.I32);
    Assert.That(Emit(Returning(IrType.I32, [cmp], new IrGenericCompare(R(cmp), I(3)))), Does.Not.Contain("func F(cmp "));
  }

  private static IrType Of(string name) => name switch {
    "i8" => IrType.I8,
    "u16" => IrType.U16,
    "i32" => IrType.I32,
    "u64" => IrType.U64,
    "f32" => IrType.F32,
    "f64" => IrType.F64,
    _ => IrType.Bool
  };

}
