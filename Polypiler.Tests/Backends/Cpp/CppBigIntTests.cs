using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Tests.BigInt;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The forms of the integer of any size (#3239): the value type <c>PlyBigInt</c> with the operators of C++'s
/// own integers, constants made once per source file, and a zero wherever nothing was stored. What the
/// operations compute is run by the native layer (<c>be-cpp-bigint.feature</c>).
/// </summary>
[TestFixture]
public sealed class CppBigIntTests {

  private static readonly IrLocal _a = L("a", IrType.BigInt), _b = L("b", IrType.BigInt), _n = L("n", IrType.I32);

  private static IrBigConst Big(BigInteger value) => new(value);

  private static BigInteger Parse(string digits) => BigInteger.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);

  private static (string Header, string Source) Emit(IrModule module, CppProfile? profile = null) {
    Assert.That(CppEmitter.Check(module, profile), Is.Empty);
    var files = CppEmitter.Emit(module, profile);
    return (files.Single(file => file.Path.EndsWith(".hpp", System.StringComparison.Ordinal)).Content, files.Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content);
  }

  private static string Source(IrType result, IrLocal[] parameters, IrExpr value) => Emit(new IrModule("M", [Function("f", result, parameters, new IrReturn(value))])).Source;

  [TestCase(IrBinaryOp.Add, "+")]
  [TestCase(IrBinaryOp.Subtract, "-")]
  [TestCase(IrBinaryOp.Multiply, "*")]
  [TestCase(IrBinaryOp.Divide, "/")]
  [TestCase(IrBinaryOp.Remainder, "%")]
  [TestCase(IrBinaryOp.And, "&")]
  [TestCase(IrBinaryOp.Or, "|")]
  [TestCase(IrBinaryOp.Xor, "^")]
  public void Operator_IsTheOneOfTheType(IrBinaryOp op, string token)
    => Assert.That(Source(IrType.BigInt, [_a, _b], Bin(op, R(_a), R(_b))), Does.Contain($"PlyBigInt f(const PlyBigInt& a, const PlyBigInt& b) {{\n  return (a {token} b);\n}}"));

  [TestCase(IrBinaryOp.Equal, "==")]
  [TestCase(IrBinaryOp.NotEqual, "!=")]
  [TestCase(IrBinaryOp.Less, "<")]
  [TestCase(IrBinaryOp.LessOrEqual, "<=")]
  [TestCase(IrBinaryOp.Greater, ">")]
  [TestCase(IrBinaryOp.GreaterOrEqual, ">=")]
  public void Comparison_IsTheOneOfTheType(IrBinaryOp op, string token)
    => Assert.That(Source(IrType.Bool, [_a], Bin(op, R(_a), Big(0))), Does.Contain($"return (a {token} ply_big_0);"));

  [TestCase(IrBinaryOp.ShiftLeft, "<<")]
  [TestCase(IrBinaryOp.ShiftRight, ">>")]
  public void Shift_TakesTheCountAsItIs(IrBinaryOp op, string token) {
    Assert.That(Source(IrType.BigInt, [_a, _n], Bin(op, R(_a), R(_n))), Does.Contain($"return (a {token} n);"));
    Assert.That(Source(IrType.BigInt, [_a], Bin(op, R(_a), I(200))), Does.Contain($"return (a {token} 200);"));
  }

  [Test]
  public void UnaryOperators_AreThoseOfTheType() {
    Assert.That(Source(IrType.BigInt, [_a], new IrUnary(IrUnaryOp.Negate, R(_a))), Does.Contain("return (-a);"));
    Assert.That(Source(IrType.BigInt, [_a], new IrUnary(IrUnaryOp.BitNot, R(_a))), Does.Contain("return (~a);"));
  }

  [TestCase("0", "ply_big_0(0LL)")]
  [TestCase("255", "ply_big_255(255LL)")]
  [TestCase("-1", "ply_big_minus_1(-1LL)")]
  [TestCase("4294967295", "ply_big_4294967295(4294967295LL)")]
  [TestCase("4294967296", "ply_big_bit32(4294967296LL)")]
  [TestCase("-4294967296", "ply_big_value(-4294967296LL)")]
  [TestCase("9223372036854775807", "ply_big_mask63(9223372036854775807LL)")]
  [TestCase("9223372036854775808", "ply_big_bit63(9223372036854775808ULL)")]
  [TestCase("-9223372036854775808", "ply_big_value((-9223372036854775807LL - 1))")]
  [TestCase("-9223372036854775809", "ply_big_value(true, {0x00000001U, 0x80000000U})")]
  [TestCase("18446744073709551615", "ply_big_mask64(18446744073709551615ULL)")]
  [TestCase("18446744073709551616", "ply_big_bit64(false, {0x00000000U, 0x00000000U, 0x00000001U})")]
  [TestCase("6364136223846793005", "ply_big_value(6364136223846793005LL)")]
  public void Constant_IsOneOfTheSourceFile(string value, string expected)
    => Assert.That(Source(IrType.BigInt, [_a], Bin(IrBinaryOp.Add, R(_a), Big(Parse(value)))), Does.Contain($"const PlyBigInt {expected};\n"));

  [Test]
  public void Constant_IsMadeOnce_AndTwoWithoutANameStayApart() {
    var text = Source(IrType.BigInt, [_a], Bin(IrBinaryOp.Multiply, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Add, R(_a), Big(7)), Big(Parse("6364136223846793005"))), Bin(IrBinaryOp.Xor, Big(Parse("-6364136223846793005")), Bin(IrBinaryOp.Add, R(_a), Big(7)))));
    Assert.That(Regex.Count(text, "const PlyBigInt ply_big_7\\("), Is.EqualTo(1));
    Assert.That(text, Does.Contain("return (((a + ply_big_7) + ply_big_value) * (ply_big_value_2 ^ (a + ply_big_7)));"));
  }

  [Test]
  public void ConstantExpression_IsFolded_UpToTheSizeThatIsWorthItsDigits() {
    Assert.That(Source(IrType.BigInt, [], Bin(IrBinaryOp.Subtract, Bin(IrBinaryOp.ShiftLeft, Big(1), I(1024)), Big(1))), Does.Contain("return ply_big_mask1024;"));
    Assert.That(Source(IrType.BigInt, [], Bin(IrBinaryOp.ShiftLeft, Big(1), I(1025))), Does.Contain("return (ply_big_1 << 1025);"));
    Assert.That(Source(IrType.BigInt, [], Bin(IrBinaryOp.ShiftLeft, Big(3), I(1024))), Does.Contain("return (ply_big_3 << 1024);"), "the count is short enough, the value is not");
    Assert.That(Source(IrType.BigInt, [], Bin(IrBinaryOp.ShiftRight, Big(-9), I(2))), Does.Contain("return ply_big_minus_3;"));
    Assert.That(Source(IrType.BigInt, [_n], Bin(IrBinaryOp.ShiftLeft, Big(1), R(_n))), Does.Contain("return (ply_big_1 << n);"));
    Assert.That(Source(IrType.BigInt, [_a], Bin(IrBinaryOp.ShiftLeft, R(_a), I(1))), Does.Contain("return (a << 1);"));
    Assert.That(Source(IrType.BigInt, [], new IrUnary(IrUnaryOp.BitNot, Big(4))), Does.Contain("return ply_big_minus_5;"));
    Assert.That(Source(IrType.BigInt, [], new IrConvert(IrType.BigInt, U64(ulong.MaxValue))), Does.Contain("return ply_big_mask64;"));
    Assert.That(Source(IrType.BigInt, [], Big(BigInteger.One << 2048)), Does.Contain("return ply_big_bit2048;"), "a constant of the source stays one, however long");
  }

  [TestCase(IrBinaryOp.Divide, "/")]
  [TestCase(IrBinaryOp.Remainder, "%")]
  public void ConstantDivisionByZero_StaysWhereItThrows(IrBinaryOp op, string token) {
    Assert.That(Source(IrType.BigInt, [], Bin(op, Big(1), Big(0))), Does.Contain($"return (ply_big_1 {token} ply_big_0);"));
    Assert.That(Source(IrType.BigInt, [], Bin(op, Big(0), Big(1))), Does.Contain("return ply_big_0;"));
  }

  [Test]
  public void Conversions_AreThoseOfTheType() {
    foreach (var type in new[] { IrType.I8, IrType.U8, IrType.I32, IrType.U32, IrType.I64, IrType.U64 })
      Assert.That(Source(IrType.BigInt, [L("v", type)], new IrConvert(IrType.BigInt, R(L("v", type)))), Does.Contain("return PlyBigInt(v);"));

    foreach (var type in new[] { IrType.F32, IrType.F64 })
      Assert.That(Source(IrType.BigInt, [L("x", type)], new IrConvert(IrType.BigInt, R(L("x", type)), IrConversion.Trap)), Does.Contain("return PlyBigInt::of_double(x);"));

    Assert.That(Source(IrType.F64, [_a], new IrConvert(IrType.F64, R(_a))), Does.Contain("return (a).to_double();"));
    Assert.That(Source(IrType.U64, [_a], new IrConvert(IrType.U64, R(_a))), Does.Contain("return (a).low();"));
    Assert.That(Source(IrType.U8, [_a], new IrConvert(IrType.U8, R(_a))), Does.Contain("return static_cast<std::uint8_t>((a).low());"));
    Assert.That(Source(IrType.I32, [_a], new IrConvert(IrType.I32, R(_a), IrConversion.Trap)), Does.Contain("return (a).fit<std::int32_t>();"));
  }

  [Test]
  public void Type_StandsInTheHeader_OnlyWhereADeclarationNamesIt() {
    var (header, source) = Emit(new IrModule("M", [Function("f", IrType.BigInt, [_a], new IrReturn(Bin(IrBinaryOp.Add, R(_a), Big(1))))]));
    Assert.That(header, Does.Contain("struct PlyBigInt {").And.Contain("Copyright (c) 2014 The Rust Project Developers"));
    Assert.That(source, Does.Not.Contain("struct PlyBigInt"));

    var twice = Function("f", IrType.I32, [_n], new IrReturn(new IrConvert(IrType.I32, Bin(IrBinaryOp.Multiply, new IrConvert(IrType.BigInt, R(_n)), Big(2)))));
    (header, source) = Emit(new IrModule("M", [twice]));
    Assert.That(header, Does.Not.Contain("PlyBigInt"));
    Assert.That(source, Does.Contain("struct PlyBigInt {").And.Contain("return static_cast<std::int32_t>(((PlyBigInt(n) * ply_big_2)).low());"));
  }

  [Test]
  public void Digits_StandInTheValue_AndTheHeaderIncludesWhatTheyUse() {
    var (header, source) = Emit(new IrModule("M", [Function("f", IrType.BigInt, [_a], new IrReturn(Bin(IrBinaryOp.Add, R(_a), Big(1))))]));
    Assert.That(header, Does.Contain("std::uint32_t few[in_place] = {};").And.Contain("std::vector<std::uint32_t> many{};"));
    Assert.That(header, Does.Contain("#include <algorithm>\n").And.Contain("#include <initializer_list>\n").And.Contain("#include <vector>\n"));
    Assert.That(source, Does.Not.Contain("std::vector"));
  }

  [Test]
  public void PlacesNothingWasStoredInto_HoldZero_AndConstantsStandBeforeGlobals() {
    var local = L("v", IrType.BigInt);
    var (total, start) = (new IrGlobal("total", IrType.BigInt, null), new IrGlobal("start", IrType.BigInt, Big(7)));
    var module = new IrModule("M", [
      Function("f", IrType.BigInt, [], new IrDeclare(local, null), new IrReturn(R(local))),
      Function("g", IrType.Array(IrType.BigInt), [_n], new IrReturn(new IrNewArray(IrType.Array(IrType.BigInt), R(_n)))),
      Function("h", IrType.BigInt, [], new IrReturn(Bin(IrBinaryOp.Add, new IrGlobalRef(total), new IrGlobalRef(start))))
    ]) { Globals = [total, start] };
    var source = Emit(module).Source;
    Assert.That(source, Does.Contain("PlyBigInt v = PlyBigInt{};").And.Contain("ply_new_array<PlyBigInt>(n)"));
    Assert.That(source, Does.Contain("const PlyBigInt ply_big_7(7LL);\nPlyBigInt ply_g_total = PlyBigInt{};\nPlyBigInt ply_g_start = ply_big_7;\n"));
  }

  [Test]
  public void EveryOperation_IsEmittedForEveryProfile() {
    foreach (var profile in AllProfiles)
      Assert.That(Emit(BigIntCases.Module(), profile).Source, Does.Contain("power = (power * ply_big_3);"));
  }

}
