using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The lowering table of the integer of any size (#3010): Go's <c>*big.Int</c>, whose values are never
/// changed once made, constants made once per package, and a zero wherever Go would leave <c>nil</c>.
/// What the operations compute is run by the Go layer (<c>be-go-bigint.feature</c>).
/// </summary>
[TestFixture]
public sealed class BigIntEmissionTests {

  private static readonly IrLocal _a = L("a", IrType.BigInt), _b = L("b", IrType.BigInt), _n = L("n", IrType.I32), _x = L("x", IrType.F64);

  private static IrBigConst Big(BigInteger value) => new(value);

  [TestCase(IrBinaryOp.Add, "Add")]
  [TestCase(IrBinaryOp.Subtract, "Sub")]
  [TestCase(IrBinaryOp.Multiply, "Mul")]
  [TestCase(IrBinaryOp.Divide, "Quo")]
  [TestCase(IrBinaryOp.Remainder, "Rem")]
  [TestCase(IrBinaryOp.And, "And")]
  [TestCase(IrBinaryOp.Or, "Or")]
  [TestCase(IrBinaryOp.Xor, "Xor")]
  public void Operator_IsTheMethodOfANewInteger(IrBinaryOp op, string method) {
    var text = Emit(Returning(IrType.BigInt, [_a, _b], Bin(op, R(_a), R(_b))));
    Assert.That(text, Does.Contain($"func F(a, b *big.Int) *big.Int {{\n\treturn new(big.Int).{method}(a, b)\n}}").And.Contain("import \"math/big\""));
  }

  [Test]
  public void UnaryOperators_AreMethodsOfANewInteger() {
    Assert.That(Body(IrType.BigInt, [_a], new IrUnary(IrUnaryOp.Negate, R(_a))), Does.Contain("return new(big.Int).Neg(a)"));
    Assert.That(Body(IrType.BigInt, [_a], new IrUnary(IrUnaryOp.BitNot, R(_a))), Does.Contain("return new(big.Int).Not(a)"));
    Assert.That(Body(IrType.BigInt, [_a, _b], Bin(IrBinaryOp.And, R(_a), new IrUnary(IrUnaryOp.BitNot, R(_b)))), Does.Contain("return new(big.Int).AndNot(a, b)"));
  }

  [TestCase(IrBinaryOp.Equal, "==", "==")]
  [TestCase(IrBinaryOp.NotEqual, "!=", "!=")]
  [TestCase(IrBinaryOp.Less, "<", ">")]
  [TestCase(IrBinaryOp.LessOrEqual, "<=", ">=")]
  [TestCase(IrBinaryOp.Greater, ">", "<")]
  [TestCase(IrBinaryOp.GreaterOrEqual, ">=", "<=")]
  public void Comparison_IsCmp_AndTheSignBesideZero(IrBinaryOp op, string written, string turned) {
    Assert.That(Body(IrType.Bool, [_a, _b], Bin(op, R(_a), R(_b))), Does.Contain($"return a.Cmp(b) {written} 0"));
    Assert.That(Body(IrType.Bool, [_a], Bin(op, R(_a), Big(0))), Does.Contain($"return a.Sign() {written} 0"));
    Assert.That(Body(IrType.Bool, [_a], Bin(op, Big(0), R(_a))), Does.Contain($"return a.Sign() {turned} 0"));
    Assert.That(Body(IrType.Bool, [_a], Bin(op, R(_a), Big(1))), Does.Contain($"return a.Cmp(plyBig1) {written} 0"));
  }

  [TestCase(IrBinaryOp.ShiftLeft, 8, "Lsh(a, 8)")]
  [TestCase(IrBinaryOp.ShiftLeft, 0, "Lsh(a, 0)")]
  [TestCase(IrBinaryOp.ShiftLeft, -3, "Rsh(a, 3)")]
  [TestCase(IrBinaryOp.ShiftRight, 64, "Rsh(a, 64)")]
  [TestCase(IrBinaryOp.ShiftRight, -1, "Lsh(a, 1)")]
  [TestCase(IrBinaryOp.ShiftRight, int.MinValue, "Lsh(a, 2147483648)")]
  public void ShiftByAConstant_IsNotMasked_AndGoesTheOtherWayBelowZero(IrBinaryOp op, int count, string expected)
    => Assert.That(Body(IrType.BigInt, [_a], Bin(op, R(_a), I(count))), Does.Contain("return new(big.Int)." + expected));

  [Test]
  public void ShiftByAVariable_GoesThroughAHelper() {
    Assert.That(Emit(Returning(IrType.BigInt, [_a, _n], Bin(IrBinaryOp.ShiftLeft, R(_a), R(_n)))), Does.Contain("return plyBigLsh(a, n)").And.Contain("func plyBigLsh(x *big.Int, n int32) *big.Int {"));
    Assert.That(Emit(Returning(IrType.BigInt, [_a, _n], Bin(IrBinaryOp.ShiftRight, R(_a), R(_n)))), Does.Contain("return plyBigRsh(a, n)").And.Contain("func plyBigRsh(x *big.Int, n int32) *big.Int {"));
  }

  [TestCase("0", "plyBig0 = big.NewInt(0)")]
  [TestCase("255", "plyBig255 = big.NewInt(255)")]
  [TestCase("-1", "plyBigMinus1 = big.NewInt(-1)")]
  [TestCase("4294967295", "plyBig4294967295 = big.NewInt(4294967295)")]
  [TestCase("4294967296", "plyBigBit32 = big.NewInt(4294967296)")]
  [TestCase("9223372036854775807", "plyBigMask63 = big.NewInt(9223372036854775807)")]
  [TestCase("9223372036854775808", "plyBigBit63 = plyBigOf(\"0x8000000000000000\")")]
  [TestCase("-9223372036854775808", "plyBigValue = big.NewInt(-9223372036854775808)")]
  [TestCase("-9223372036854775809", "plyBigValue = plyBigOf(\"-0x8000000000000001\")")]
  [TestCase("18446744073709551615", "plyBigMask64 = plyBigOf(\"0xffffffffffffffff\")")]
  [TestCase("6364136223846793005", "plyBigValue = big.NewInt(6364136223846793005)")]
  public void Constant_IsAVariableOfThePackage(string value, string expected) {
    var text = Emit(Returning(IrType.BigInt, [_a], Bin(IrBinaryOp.Add, R(_a), Big(BigInteger.Parse(value, System.Globalization.CultureInfo.InvariantCulture)))));
    Assert.That(text, Does.Contain("var " + expected + "\n"));
  }

  [Test]
  public void Constant_IsMadeOnce_HoweverOftenItIsUsed() {
    var text = Emit(Returning(IrType.BigInt, [_a], Bin(IrBinaryOp.Multiply, Bin(IrBinaryOp.Add, R(_a), Big(7)), Big(7))));
    Assert.That(text.Split("big.NewInt(7)"), Has.Length.EqualTo(2));
    Assert.That(text, Does.Contain("return new(big.Int).Mul(new(big.Int).Add(a, plyBig7), plyBig7)"));
  }

  [Test]
  public void ConstantExpression_IsFolded_UpToTheSizeThatIsWorthALiteral() {
    Assert.That(Body(IrType.BigInt, [], Bin(IrBinaryOp.Subtract, Bin(IrBinaryOp.ShiftLeft, Big(1), I(1024)), Big(1))), Does.Contain("return plyBigMask1024"));
    Assert.That(Body(IrType.BigInt, [], Bin(IrBinaryOp.ShiftLeft, Big(1), I(1025))), Does.Contain("return new(big.Int).Lsh(plyBig1, 1025)"));
    Assert.That(Body(IrType.BigInt, [], new IrConvert(IrType.BigInt, I(-5))), Does.Contain("return plyBigMinus5"));
    Assert.That(Body(IrType.BigInt, [], Bin(IrBinaryOp.Divide, Big(1), Big(0))), Does.Contain("return new(big.Int).Quo(plyBig1, plyBig0)"), "the trap stays where it is");
  }

  [Test]
  public void Conversions_FromAnInteger_AreExact() {
    foreach (var type in new[] { IrType.I8, IrType.U8, IrType.I32, IrType.U32 })
      Assert.That(Body(IrType.BigInt, [L("v", type)], new IrConvert(IrType.BigInt, R(L("v", type)))), Does.Contain("return big.NewInt(int64(v))"));

    var (wide, word) = (L("v", IrType.I64), L("v", IrType.U64));
    Assert.That(Body(IrType.BigInt, [wide], new IrConvert(IrType.BigInt, R(wide))), Does.Contain("return big.NewInt(v)"));
    Assert.That(Body(IrType.BigInt, [word], new IrConvert(IrType.BigInt, R(word))), Does.Contain("return new(big.Int).SetUint64(v)"));
  }

  [Test]
  public void Conversions_ToAnInteger_NeverAskGoForAValueItLeavesOpen() {
    Assert.That(Body(IrType.U64, [_a], new IrConvert(IrType.U64, R(_a))), Does.Contain("return plyBigLow(a)"));
    Assert.That(Body(IrType.U8, [_a], new IrConvert(IrType.U8, R(_a))), Does.Contain("return uint8(plyBigLow(a))"));
    var text = Emit(Returning(IrType.I32, [_a], new IrConvert(IrType.I32, R(_a), IrConversion.Trap)));
    Assert.That(text, Does.Contain("return plyBigToInt32(a)").And.Contain("if !x.IsInt64() {").And.Contain("panic(\"integer overflow\")"));
    Assert.That(Emit(Returning(IrType.U64, [_a], new IrConvert(IrType.U64, R(_a), IrConversion.Trap))), Does.Contain("return plyBigToUint64(a)").And.Contain("if !x.IsUint64() {"));
    Assert.That(Emit(Returning(IrType.I64, [_a], new IrConvert(IrType.I64, R(_a), IrConversion.Trap))), Does.Contain("return plyBigToInt64(a)").And.Contain("return x.Int64()"));
  }

  [Test]
  public void Conversions_OfADouble_GoThroughHelpers() {
    Assert.That(Body(IrType.F64, [_a], new IrConvert(IrType.F64, R(_a))), Does.Contain("return plyBigToFloat64(a)"));
    Assert.That(Body(IrType.BigInt, [_x], new IrConvert(IrType.BigInt, R(_x), IrConversion.Trap)), Does.Contain("return plyBigFromFloat64(x)"));
    var single = L("x", IrType.F32);
    Assert.That(Body(IrType.BigInt, [single], new IrConvert(IrType.BigInt, R(single), IrConversion.Trap)), Does.Contain("return plyBigFromFloat64(float64(x))"));
  }

  [Test]
  public void PlacesNothingWasStoredInto_HoldZero_NotNil() {
    var local = L("v", IrType.BigInt);
    var global = new IrGlobal("total", IrType.BigInt, null);
    var module = new IrModule("M", [
      Function("f", IrType.BigInt, [], new IrDeclare(local, null), new IrReturn(R(local))),
      Function("g", IrType.Array(IrType.BigInt), [_n], new IrReturn(new IrNewArray(IrType.Array(IrType.BigInt), R(_n)))),
      Function("h", IrType.BigInt, [], new IrReturn(new IrGlobalRef(global)))
    ]) { Globals = [global] };
    var text = Emit(module);
    Assert.That(text, Does.Contain("v := plyBig0").And.Contain("return plyNewBigs(int(n))").And.Contain("var total = plyBig0"));
  }

  [Test]
  public void ObjectWithAField_StartsAtZero_WhereItsConstructorDoesNotStoreFirst() {
    var (first, second, third) = (new IrField("First", IrType.BigInt, false), new IrField("Second", IrType.BigInt, false), new IrField("Third", IrType.BigInt, false));
    var root = new IrClassType("Root");
    root.Define([first, second, third, new IrField("Count", IrType.I32, false)]);
    var rooted = new IrConstructor("Root..ctor");
    root.DefineMembers([rooted], [], [], []);
    var leaf = new IrClassType("Leaf");
    var own = new IrField("Own", IrType.BigInt, false);
    leaf.Define([own]);
    leaf.Inherit(root, []);
    var constructor = new IrConstructor("Leaf..ctor");
    leaf.DefineMembers([constructor], [], [], []);
    var (self, derived) = (L("this", IrType.Object(root)), L("this", IrType.Object(leaf)));
    var module = new IrModule("M", [
      Function("Root..ctor", IrType.Void, [self, _a], new IrFieldStore(R(self), first, R(_a)), new IrFieldStore(R(self), second, new IrFieldLoad(R(self), third))),
      Function("Leaf..ctor", IrType.Void, [derived, _a], new IrExprStmt(new IrCall("Root..ctor", IrType.Void, [R(derived), R(_a)])), new IrFieldStore(R(derived), own, R(_a))),
      Function("f", IrType.Object(root), [_a], new IrReturn(new IrNew(IrType.Object(root), rooted, [R(_a)]))),
      Function("g", IrType.Object(leaf), [_a], new IrReturn(new IrNew(IrType.Object(leaf), constructor, [R(_a)])))
    ]) { Types = [root, leaf] };
    var text = Emit(module);
    Assert.That(text, Does.Contain("&Root{Second: plyBig0, Third: plyBig0}"), "the constructor stores the first field before it reads one");
    Assert.That(text, Does.Contain("&Leaf{Root: Root{First: plyBig0, Second: plyBig0, Third: plyBig0}, Own: plyBig0}"), "the constructor of the base class runs first");
  }

  [Test]
  public void Assignment_NeverChangesAValueInPlace() {
    var one = Big(1);
    var text = Emit(new IrModule("M", [Function("f", IrType.BigInt, [_a], new IrAssign(_a, Bin(IrBinaryOp.Add, R(_a), one)), new IrReturn(R(_a)))]));
    Assert.That(text, Does.Contain("a = new(big.Int).Add(a, plyBig1)").And.Not.Contain("a++").And.Not.Contain("a.Add("));
  }

  [Test]
  public void CheckedConversion_TestsTheRangeOfEveryWidth() {
    foreach (var (type, name, test) in new[] {
      (IrType.I8, "Int8", "if v < -128 || v > 127 {"), (IrType.U8, "Uint8", "if v < 0 || v > 255 {"), (IrType.I16, "Int16", "if v < -32768 || v > 32767 {"),
      (IrType.U16, "Uint16", "if v < 0 || v > 65535 {"), (IrType.I32, "Int32", "if v < -2147483648 || v > 2147483647 {"), (IrType.U32, "Uint32", "if v < 0 || v > 4294967295 {")
    })
      Assert.That(Emit(Returning(type, [_a], new IrConvert(type, R(_a), IrConversion.Trap))), Does.Contain($"func plyBigTo{name}(x *big.Int) ").And.Contain(test));
  }

}
