using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The casts of integers in C++ (#3332): written where the type changes and nowhere else, with the values of
/// the interpreter and without an overflow C++ leaves undefined.
/// </summary>
[TestFixture]
public sealed class CppIntegerCastTests {

  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];
  private static readonly IrType[] _wide = [IrType.I32, IrType.U32, IrType.I64, IrType.U64];
  private static readonly int[] _counts = [0, 1, 7, 31, 32, 33, 63, 64, 65, -1];

  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _v = L("v", IrType.U32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _j = L("j", IrType.I32);
  private static readonly IrLocal _b = L("b", IrType.U8);
  private static readonly IrLocal _s = L("s", IrType.I8);
  private static readonly IrLocal _l = L("l", IrType.I64);
  private static readonly IrLocal _w = L("w", IrType.U64);
  private static readonly IrLocal _t = L("t", IrType.Bool);
  private static readonly IrLocal _x = L("x", IrType.List(IrType.U32));

  private static IrConvert To(IrType type, IrExpr operand) => new(type, operand);

  private static IrIntrinsic Rotl(IrExpr value, IrExpr count) => new(IrIntrinsicOp.RotateLeft, value.Type, [value, count]);

  private static IrExpr Count(IrIntrinsicOp op, IrExpr value) => new IrIntrinsic(op, IrType.I32, [value]);

  private static IEnumerable<TestCaseData> Texts() {
    static TestCaseData Row(string name, IrExpr value, string text) => new TestCaseData(value, text).SetArgDisplayNames(name);
    yield return Row("unsigned sum", Bin(IrBinaryOp.Add, R(_u), R(_v)), "u + v");
    yield return Row("unsigned, nested", Bin(IrBinaryOp.Multiply, Bin(IrBinaryOp.Xor, R(_u), To(IrType.U32, R(_b))), U(16777619)), "(u ^ static_cast<std::uint32_t>(b)) * 16777619u");
    yield return Row("signed sum", Bin(IrBinaryOp.Add, R(_i), I(1)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(i) + 1u)");
    yield return Row("signed, nested", Bin(IrBinaryOp.Subtract, Bin(IrBinaryOp.Multiply, R(_i), R(_j)), R(_i)),
      "static_cast<std::int32_t>((static_cast<std::uint32_t>(i) * static_cast<std::uint32_t>(j)) - static_cast<std::uint32_t>(i))");
    yield return Row("a negative constant added", Bin(IrBinaryOp.Add, R(_i), I(-5)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(i) - 5u)");
    yield return Row("a negative constant subtracted", Bin(IrBinaryOp.Subtract, R(_l), I64(-5)), "static_cast<std::int64_t>(static_cast<std::uint64_t>(l) + 5ULL)");
    yield return Row("the smallest constant added", Bin(IrBinaryOp.Add, R(_i), I(int.MinValue)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(i) - 2147483648u)");
    yield return Row("signed mask", Bin(IrBinaryOp.And, R(_i), I(255)), "i & 255");
    yield return Row("signed or of bytes", Bin(IrBinaryOp.Or, Bin(IrBinaryOp.ShiftLeft, To(IrType.I32, R(_b)), I(8)), To(IrType.I32, R(_b))),
      "static_cast<std::int32_t>((static_cast<std::uint32_t>(b) << 8) | static_cast<std::uint32_t>(b))");
    yield return Row("signed or around a sum", Bin(IrBinaryOp.Or, R(_i), Bin(IrBinaryOp.And, I(7), Bin(IrBinaryOp.Add, R(_i), R(_j)))),
      "static_cast<std::int32_t>(static_cast<std::uint32_t>(i) | (7u & (static_cast<std::uint32_t>(i) + static_cast<std::uint32_t>(j))))");
    yield return Row("complement, signed", new IrUnary(IrUnaryOp.BitNot, R(_i)), "~i");
    yield return Row("complement, unsigned", new IrUnary(IrUnaryOp.BitNot, R(_u)), "~u");
    yield return Row("complement of a sum", new IrUnary(IrUnaryOp.BitNot, Bin(IrBinaryOp.Add, R(_i), I(1))), "static_cast<std::int32_t>(~(static_cast<std::uint32_t>(i) + 1u))");
    yield return Row("negation", new IrUnary(IrUnaryOp.Negate, R(_i)), "static_cast<std::int32_t>(0u - static_cast<std::uint32_t>(i))");
    yield return Row("shift by a constant", Bin(IrBinaryOp.ShiftLeft, R(_u), I(33)), "u << 1");
    yield return Row("shift by a value", Bin(IrBinaryOp.ShiftRight, R(_u), R(_i)), "u >> (i & 31)");
    yield return Row("shift by a masked value", Bin(IrBinaryOp.ShiftRight, R(_u), Bin(IrBinaryOp.And, R(_i), I(31))), "u >> (i & 31)");
    yield return Row("shift by a wider mask", Bin(IrBinaryOp.ShiftRight, R(_u), Bin(IrBinaryOp.And, R(_i), I(63))), "u >> ((i & 63) & 31)");
    yield return Row("signed shift right", Bin(IrBinaryOp.ShiftRight, R(_i), I(4)), "i >> 4");
    yield return Row("signed shift right of a constant", Bin(IrBinaryOp.ShiftRight, I64(-9), R(_i)), "static_cast<std::int64_t>(-9LL >> (i & 63))");
    yield return Row("logical shift right of a signed value", Bin(IrBinaryOp.ShiftRightLogical, R(_i), I(4)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(i) >> 4)");
    yield return Row("64 bits", Bin(IrBinaryOp.Xor, R(_w), R(_w)), "w ^ w");
    yield return Row("64 bits with a literal", Bin(IrBinaryOp.Multiply, R(_w), U64(3)), "static_cast<std::uint64_t>(w * 3ULL)");
    yield return Row("64 bits, a literal inside", Bin(IrBinaryOp.Add, R(_w), Bin(IrBinaryOp.Multiply, R(_w), U64(3))), "static_cast<std::uint64_t>(w + (w * 3ULL))");
    yield return Row("64 bits, signed mask", Bin(IrBinaryOp.And, R(_l), I64(255)), "static_cast<std::int64_t>(l & 255LL)");
    yield return Row("64 bits with a literal, compared", Bin(IrBinaryOp.NotEqual, Bin(IrBinaryOp.And, R(_w), U64(1)), U64(0)), "(w & 1ULL) != 0ULL");
    yield return Row("64 bits, signed mask, compared", Bin(IrBinaryOp.Less, I64(0), Bin(IrBinaryOp.And, R(_l), I64(255))), "0LL < (l & 255LL)");
    yield return Row("signed sum, compared", Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Add, R(_i), I(1)), R(_j)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(i) + 1u) < j");
    yield return Row("low half of a product", To(IrType.U32, Bin(IrBinaryOp.Multiply, R(_w), R(_w))), "static_cast<std::uint32_t>(w * w)");
    yield return Row("to the other sign", To(IrType.U32, R(_i)), "static_cast<std::uint32_t>(i)");
    yield return Row("to the other sign, computed", To(IrType.U32, Bin(IrBinaryOp.Add, R(_i), I(1))), "static_cast<std::uint32_t>(i) + 1u");
    yield return Row("there and back", To(IrType.I32, To(IrType.U32, R(_i))), "i");
    yield return Row("through a wider type", To(IrType.U8, To(IrType.I32, To(IrType.U32, R(_w)))), "static_cast<std::uint8_t>(w)");
    yield return Row("through a narrower type", To(IrType.U32, To(IrType.U8, R(_u))), "static_cast<std::uint32_t>(static_cast<std::uint8_t>(u))");
    yield return Row("the sign of a byte", To(IrType.U32, R(_s)), "static_cast<std::uint32_t>(s)");
    yield return Row("low byte of a signed product", To(IrType.U8, Bin(IrBinaryOp.Multiply, R(_i), R(_j))), "static_cast<std::uint8_t>(static_cast<std::uint32_t>(i) * static_cast<std::uint32_t>(j))");
    yield return Row("a choice", Bin(IrBinaryOp.Add, R(_u), new IrConditional(R(_t), R(_u), U(0))), "u + (t ? u : 0u)");
    yield return Row("a choice of 64 bits", Bin(IrBinaryOp.Xor, R(_w), new IrConditional(R(_t), R(_w), U64(0))), "w ^ static_cast<std::uint64_t>(t ? w : 0ULL)");
    yield return Row("rotation", Rotl(Bin(IrBinaryOp.Add, R(_u), R(_v)), I(13)), "std::rotl(u + v, 13)");
    yield return Row("rotation of a signed value", Rotl(R(_i), R(_j)), "static_cast<std::int32_t>(std::rotl(static_cast<std::uint32_t>(i), j))");
    yield return Row("rotation of a byte", Rotl(R(_b), I(3)), "std::rotl(b, 3)");
    yield return Row("rotation of a literal", Rotl(U64(5), R(_i)), "static_cast<std::uint64_t>(std::rotl(5ULL, i))");
    IrExpr Xor(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Xor, left, right);
    var (u, v) = (To(IrType.I32, R(_u)), To(IrType.I32, R(_v)));
    yield return Row("rotations combined", Xor(Rotl(R(_u), I(1)), Rotl(R(_u), I(2))), "std::rotl(u, 1) ^ std::rotl(u, 2)");
    yield return Row("bits of unsigned values, unsigned", To(IrType.U32, Xor(u, v)), "u ^ v");
    yield return Row("bits of unsigned values, nested", To(IrType.U32, Bin(IrBinaryOp.And, u, Xor(v, new IrUnary(IrUnaryOp.BitNot, u)))), "u & (v ^ (~u))");
    yield return Row("bits of unsigned values, signed", Xor(u, v), "static_cast<std::int32_t>(u ^ v)");
    yield return Row("bits of unsigned values, wider", To(IrType.I64, Xor(u, v)), "static_cast<std::int64_t>(static_cast<std::int32_t>(u ^ v))");
    yield return Row("bits of unsigned values, 64 bits", To(IrType.U64, Xor(To(IrType.I64, R(_w)), To(IrType.I64, R(_w)))), "w ^ w");
    yield return Row("bits of both signs, unsigned", To(IrType.U32, Xor(R(_i), u)), "static_cast<std::uint32_t>(i) ^ u");
    yield return Row("bits of both signs, signed", Xor(R(_i), u), "i ^ static_cast<std::int32_t>(u)");
    yield return Row("bits of signed values, unsigned", To(IrType.U32, Xor(R(_i), R(_j))), "static_cast<std::uint32_t>(i ^ j)");
    yield return Row("bits of signed values, one of them alone", To(IrType.U32, Bin(IrBinaryOp.And, R(_i), I(255))), "static_cast<std::uint32_t>(i & 255)");
    yield return Row("complement of an unsigned value, unsigned", To(IrType.U32, new IrUnary(IrUnaryOp.BitNot, u)), "~u");
    yield return Row("complement of an unsigned value, signed", new IrUnary(IrUnaryOp.BitNot, u), "~static_cast<std::int32_t>(u)");
    yield return Row("low byte of unsigned bits", To(IrType.U8, Bin(IrBinaryOp.And, To(IrType.I32, Bin(IrBinaryOp.ShiftRightLogical, R(_u), I(8))), I(255))), "static_cast<std::uint8_t>((u >> 8) & 255u)");
    yield return Row("bits of a wider value", To(IrType.U32, Xor(To(IrType.I32, R(_w)), u)), "static_cast<std::uint32_t>(w) ^ u");
    var (b, s) = (To(IrType.I32, R(_b)), To(IrType.I32, R(_s)));
    yield return Row("bytes combined", To(IrType.U8, Xor(b, b)), "static_cast<std::uint8_t>(b ^ b)");
    yield return Row("bytes combined, unsigned", To(IrType.U32, Xor(b, b)), "static_cast<std::uint32_t>(b ^ b)");
    yield return Row("a byte masked", Bin(IrBinaryOp.And, b, I(1)), "b & 1");
    yield return Row("a byte widened twice", Xor(R(_i), To(IrType.I32, To(IrType.U32, R(_s)))), "i ^ s");
    yield return Row("a byte beside unsigned bits", To(IrType.U32, Xor(b, u)), "static_cast<std::uint32_t>(b) ^ u");
    yield return Row("complement of a byte", new IrUnary(IrUnaryOp.BitNot, s), "~static_cast<std::int32_t>(s)");
    var element = new IrCollection(IrCollectionOp.ListGet, IrType.U32, [R(_x), R(_i)]);
    yield return Row("elements of a list", Xor(element, element), "ply_at(x, i) ^ ply_at(x, i)");
    yield return Row("a length masked", Bin(IrBinaryOp.And, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(_x)]), I(7)), "static_cast<std::int32_t>(x.size()) & 7");
    yield return Row("set bits", Count(IrIntrinsicOp.PopCount, R(_u)), "std::popcount(u)");
    yield return Row("set bits of a signed byte", Count(IrIntrinsicOp.PopCount, R(_s)), "std::popcount(static_cast<std::uint8_t>(s))");
  }

  [TestCaseSource(nameof(Texts))]
  public void ACast_StandsWhereTheTypeChanges(IrExpr value, string text) => Assert.That(Source(value, CppProfile.Cpp20), Does.Contain($"  return {text};\n"));

  [Test]
  public void AByteSwap_NeedsNoCastOfAnUnsignedValue() {
    var swapped = new IrIntrinsic(IrIntrinsicOp.ByteSwap, IrType.U32, [R(_u)]);
    Assert.That(Source(swapped, CppProfile.Cpp23), Does.Contain("  return std::byteswap(u);\n"));
    Assert.That(Source(swapped, CppProfile.Cpp20), Does.Contain("  return ply_byteswap<std::uint32_t>(u);\n"));
  }

  [Test]
  public void ASignedShiftRight_BeforeCpp20_CallsItsHelper()
    => Assert.That(Source(Bin(IrBinaryOp.ShiftRight, R(_i), I(4)), CppProfile.Cpp17), Does.Contain("  return ply_ashr<std::int32_t>(i, 4);\n"));

  [Test]
  public void ATrappingOperation_KeepsItsHelper() {
    Assert.That(Source(Bin(IrBinaryOp.AddChecked, R(_i), I(1)), CppProfile.Cpp20), Does.Contain("  return ply_checked_add<std::int32_t>(i, 1);\n"));
    Assert.That(Source(new IrConvert(IrType.U8, To(IrType.I32, R(_u)), IrConversion.Trap), CppProfile.Cpp20), Does.Contain("  return ply_checked_conv<std::uint8_t>(static_cast<std::int32_t>(u));\n"));
    // What a trapping conversion lets through is its own value, not that of its operand.
    Assert.That(Source(To(IrType.U8, new IrConvert(IrType.U32, R(_i), IrConversion.Trap)), CppProfile.Cpp20), Does.Contain("  return static_cast<std::uint8_t>(ply_checked_conv<std::uint32_t>(i));\n"));
  }

  [Test]
  public void AnEnum_IsCombinedAsItsValues() {
    var flags = new IrEnumType("Flags", IrType.I32, [new("A", 1), new("B", 2)], isFlags: true) { IsPublic = true };
    var type = IrType.Enum(flags);
    var flag = L("flag", type);
    var function = Function("both", type, [flag], new IrReturn(Bin(IrBinaryOp.Or, R(flag), new IrUnary(IrUnaryOp.BitNot, C(type, 1)))));
    var module = new IrModule("Casts", [function]) { Types = [flags] };
    Assert.That(Text(module, CppProfile.Cpp20), Does.Contain(
      "  return static_cast<Flags>(static_cast<std::int32_t>(static_cast<std::uint32_t>(flag) | (~static_cast<std::uint32_t>(Flags::A))));\n"));
  }

  [Test]
  public void ATextInParentheses_LosesOnlyThoseAroundAllOfIt() {
    // The parentheses in a literal are none of the text, which is left as it is then.
    static IrExpr First(string text) => new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [new IrStrConst(text), I(0)]);
    Assert.That(Source(To(IrType.I32, new IrConditional(R(_t), First("("), First(")"))), CppProfile.Cpp20),
      Does.Contain("  return static_cast<std::int32_t>(t ? ply_str_at(std::string(\"(\"), 0) : ply_str_at(std::string(\")\"), 0));\n"));
    Assert.That(Source(To(IrType.U8, Bin(IrBinaryOp.And, Bin(IrBinaryOp.Or, R(_i), R(_j)), Bin(IrBinaryOp.Xor, R(_i), R(_j)))), CppProfile.Cpp20), Does.Contain("  return static_cast<std::uint8_t>((i | j) & (i ^ j));\n"));
  }

  /// <summary>Every operation on two values of a type, on the edges of the type and a pattern.</summary>
  [Test, Category("Slow")]
  public void EveryOperation_ComputesTheValueOfTheInterpreter([Values] CppStandard standard) {
    var cases = new Cases();
    foreach (var type in _wide) {
      var (a, b) = (L("a", type), L("b", type));
      foreach (var op in new[] { IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor }) {
        cases.Add(type, [a, b], Bin(op, R(a), R(b)));
        cases.Add(type, [a, b], new IrUnary(IrUnaryOp.BitNot, Bin(op, Bin(IrBinaryOp.Add, R(a), R(b)), Bin(IrBinaryOp.And, R(b), R(a)))));
        // The bits of the other sign, taken in either type (#3510).
        var other = type.Bits == 64 ? type.IsSigned ? IrType.U64 : IrType.I64 : type.IsSigned ? IrType.U32 : IrType.I32;
        var bits = Bin(IrBinaryOp.Xor, new IrUnary(IrUnaryOp.BitNot, To(other, R(a))), Bin(op, To(other, R(b)), To(other, R(a))));
        cases.Add(type, [a, b], To(type, bits));
        cases.Add(other, [a, b], bits);
        cases.Add(IrType.U8, [a, b], To(IrType.U8, bits));
        cases.Add(IrType.I64, [a, b], To(IrType.I64, bits));
        foreach (var constant in Values(type))
          cases.Add(type, [a], Bin(op, R(a), C(type, constant)));
      }

      if (type.IsSigned)
        cases.Add(type, [a], new IrUnary(IrUnaryOp.Negate, R(a)));
    }

    // Values of fewer bits, which C++ promotes (#3510).
    foreach (var type in _integers.Except(_wide)) {
      var (a, b) = (L("a", type), L("b", type));
      foreach (var op in new[] { IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor })
        foreach (var result in _integers)
          cases.Add(result, [a, b], To(result, Bin(op, To(IrType.I32, R(a)), Bin(IrBinaryOp.Xor, new IrUnary(IrUnaryOp.BitNot, To(IrType.I32, R(b))), To(IrType.I32, To(IrType.U32, R(a)))))));
    }

    cases.Check(standard);
  }

  /// <summary>Shifts and rotations by counts below, at and above the width, constant and not.</summary>
  [Test, Category("Slow")]
  public void EveryShiftAndRotation_ComputesTheValueOfTheInterpreter([Values] CppStandard standard) {
    var cases = new Cases();
    foreach (var type in _integers) {
      var (a, n) = (L("a", type), L("n", IrType.I32));
      foreach (var count in new IrExpr[] { R(n), Bin(IrBinaryOp.And, R(n), I(type.Bits - 1)) }.Concat(_counts.Select(count => I(count)))) {
        IrLocal[] parameters = count is IrConst ? [a] : [a, n];
        foreach (var op in new[] { IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight, IrBinaryOp.ShiftRightLogical })
          if (type.IsWideInteger)
            cases.Add(type, parameters, Bin(op, R(a), count));
        foreach (var op in new[] { IrIntrinsicOp.RotateLeft, IrIntrinsicOp.RotateRight })
          cases.Add(type, parameters, new IrIntrinsic(op, type, [R(a), count]));
      }

      foreach (var op in new[] { IrIntrinsicOp.PopCount, IrIntrinsicOp.LeadingZeroCount, IrIntrinsicOp.TrailingZeroCount })
        cases.Add(IrType.I32, [a], new IrIntrinsic(op, IrType.I32, [R(a)]));
      if (type.Bits > 8)
        cases.Add(type, [a], new IrIntrinsic(IrIntrinsicOp.ByteSwap, type, [R(a)]));
    }

    cases.Check(standard);
  }

  /// <summary>Conversions between every two types, alone and through every third one, of a value and of a sum.</summary>
  [Test, Category("Slow")]
  public void EveryConversion_ComputesTheValueOfTheInterpreter([Values] CppStandard standard) {
    var cases = new Cases();
    foreach (var from in _integers) {
      var a = L("a", from);
      foreach (var to in _integers) {
        cases.Add(to, [a], To(to, R(a)));
        if (from.IsWideInteger)
          cases.Add(to, [a], To(to, Bin(IrBinaryOp.Add, R(a), C(from, 100))));
        foreach (var between in _integers)
          cases.Add(to, [a], To(to, To(between, R(a))));
      }
    }

    cases.Check(standard);
  }

  /// <summary>Steps of a variable and of an element, over the end of the type.</summary>
  [Test, Category("Slow")]
  public void EveryStep_ComputesTheValueOfTheInterpreter([Values] CppStandard standard) {
    var cases = new Cases();
    foreach (var type in _integers)
      foreach (var increment in new[] { true, false })
        foreach (var postfix in new[] { true, false }) {
          var (a, stepped) = (L("a", type), L("stepped", type));
          cases.Add(type, [a], new IrStep(R(a), increment, postfix, false));
          cases.Add(type, [a], new IrDeclare(stepped, new IrStep(R(a), increment, postfix, false)), new IrAssign(stepped, R(a)), new IrReturn(R(stepped)));
        }

    cases.Check(standard);
  }

  private static long[] Values(IrType type) {
    var (least, most) = type.IsSigned ? (-1L << (type.Bits - 1), ~(-1L << (type.Bits - 1))) : (0L, type.Bits == 64 ? -1L : (1L << type.Bits) - 1);
    var pattern = unchecked((long)0x9E3779B97F4A7C15UL);
    var cut = type.Bits == 64 ? pattern : type.IsSigned ? pattern << (64 - type.Bits) >> (64 - type.Bits) : pattern & most;
    return type.IsSigned ? [0, 1, -1, least, most, cut] : [0, 1, most, 1L << (type.Bits - 1), cut];
  }

  private static string Source(IrExpr value, CppProfile profile)
    => Text(new("Casts", [Function("f", value.Type, [_u, _v, _i, _j, _b, _s, _l, _w, _t, _x], new IrReturn(value))]), profile);

  private static string Text(IrModule module, CppProfile profile) => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>Functions of one expression, called with every combination of the values of their parameters.</summary>
  internal sealed class Cases {

    private readonly List<IrFunction> _functions = [];

    public void Add(IrType result, IrLocal[] parameters, IrExpr value) => this.Add(result, parameters, new IrReturn(value));

    public void Add(IrType result, IrLocal[] parameters, params IrStmt[] body) => this._functions.Add(Function($"f{this._functions.Count}", result, parameters, body));

    /// <summary>Compiles the functions so that undefined behaviour ends the program, and compares every value.</summary>
    public void Check(CppStandard standard) {
      var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
      var module = Legalize(new("Casts", this._functions), profile);
      var calls = new StringBuilder();
      var expected = new List<string>();
      foreach (var function in this._functions) {
        var inputs = function.Parameters.Select(parameter => parameter.Name == "n" ? [.. _counts.Select(count => (long)count)] : Values(parameter.Type)).ToArray();
        foreach (var first in inputs[0])
          foreach (var second in inputs.Length > 1 ? inputs[1] : [0L]) {
            long[] arguments = inputs.Length > 1 ? [first, second] : [first];
            var value = Eval(module, function.Name, [.. arguments.Select((argument, index) => Boxed(function.Parameters[index].Type, argument))]);
            expected.Add($"{function.Name}({string.Join(", ", arguments)}) = {Convert.ToString(value, CultureInfo.InvariantCulture)}");
            calls.Append($"  show({string.Join(", ", arguments.Select(argument => $"static_cast<long long>({unchecked((ulong)argument)}ULL)").Prepend($"\"{function.Name}\", casts::{function.Name}"))});\n");
          }
      }

      var output = CompileAndRun(module, profile, $$"""
        #include "casts.hpp"
        #include <iostream>

        template <typename R, typename A>
        void show(const char* name, R (*f)(A), long long a) {
          std::cout << name << '(' << a << ") = " << +f(static_cast<A>(a)) << '\n';
        }

        template <typename R, typename A, typename B>
        void show(const char* name, R (*f)(A, B), long long a, long long b) {
          std::cout << name << '(' << a << ", " << b << ") = " << +f(static_cast<A>(a), static_cast<B>(b)) << '\n';
        }

        int main() {
        {{calls}}}
        """, flags: ["-O0", "-fsanitize=undefined", "-fsanitize-trap=undefined"]);
      Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
    }

    private static object Boxed(IrType type, long value) => type.Kind switch {
      IrTypeKind.I8 => unchecked((sbyte)value),
      IrTypeKind.U8 => unchecked((byte)value),
      IrTypeKind.I16 => unchecked((short)value),
      IrTypeKind.U16 => unchecked((ushort)value),
      IrTypeKind.I32 => unchecked((int)value),
      IrTypeKind.U32 => unchecked((uint)value),
      IrTypeKind.I64 => value,
      _ => unchecked((ulong)value)
    };

  }

}
