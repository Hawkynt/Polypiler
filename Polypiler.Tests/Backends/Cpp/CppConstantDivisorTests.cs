using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Quotients and remainders of integers by a constant that never traps (#4130): the operator of C++, and the helper that tests the divisor for every other one.</summary>
[TestFixture]
public sealed class CppConstantDivisorTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _l = L("l", IrType.I64);
  private static readonly IrLocal _w = L("w", IrType.U64);
  private static readonly IrLocal _b = L("b", IrType.U8);

  private static IrBinary Div(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Divide, left, right);

  private static IrBinary Rem(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Remainder, left, right);

  private static IrConvert To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new(type, value, contract);

  private static IEnumerable<TestCaseData> Divisions() {
    static TestCaseData Row(string name, IrExpr value, string text) => new TestCaseData(value, text).SetArgDisplayNames(name);
    yield return Row("a quotient", Div(R(_n), I(8)), "n / 8");
    yield return Row("a remainder", Rem(R(_n), I(8)), "n % 8");
    yield return Row("by one", Div(R(_n), I(1)), "n / 1");
    yield return Row("by zero", Rem(R(_n), I(0)), "ply_rem<std::int32_t>(n, 0)");
    yield return Row("by minus one", Div(R(_n), I(-1)), "ply_div<std::int32_t>(n, -1)");
    yield return Row("by minus two", Div(R(_n), I(-2)), "n / -2");
    yield return Row("by the smallest number", Rem(R(_n), I(int.MinValue)), "n % (-2147483647 - 1)");
    yield return Row("by a variable", Rem(R(_n), R(_n)), "ply_rem<std::int32_t>(n, n)");
    yield return Row("unsigned", Rem(R(_u), U(10)), "u % 10u");
    yield return Row("unsigned by the largest number", Div(R(_u), U(uint.MaxValue)), "u / 4294967295u");
    yield return Row("unsigned by zero", Div(R(_u), U(0)), "ply_div<std::uint32_t>(u, 0u)");
    yield return Row("64 bits", Rem(R(_l), I64(10)), "l % 10");
    yield return Row("64 bits by the largest number of 32", Div(R(_l), I64(int.MaxValue)), "l / 2147483647");
    yield return Row("64 bits by one more", Div(R(_l), I64(int.MaxValue + 1L)), "static_cast<std::int64_t>(l / 2147483648LL)");
    yield return Row("64 bits below zero", Div(R(_l), I64(-7)), "l / -7");
    yield return Row("64 bits by minus one", Rem(R(_l), I64(-1)), "ply_rem<std::int64_t>(l, -1LL)");
    yield return Row("64 bits unsigned", Rem(R(_w), U64(10)), "w % 10u");
    yield return Row("64 bits unsigned by the largest number of 32", Div(R(_w), U64(uint.MaxValue)), "w / 4294967295u");
    yield return Row("64 bits unsigned by one more", Div(R(_w), U64(uint.MaxValue + 1UL)), "static_cast<std::uint64_t>(w / 4294967296ULL)");
    yield return Row("64 bits unsigned by the largest number", Rem(R(_w), U64(ulong.MaxValue)), "static_cast<std::uint64_t>(w % 18446744073709551615ULL)");
    yield return Row("a byte", Rem(To(IrType.I32, R(_b)), I(10)), "b % 10");
    yield return Row("computed in 32 bits", To(IrType.I32, Rem(Bin(IrBinaryOp.Add, To(IrType.I64, R(_b)), I64(1)), I64(4)), IrConversion.Trap), "(b + 1) % 4");
    yield return Row("computed in 32 bits, a quotient", To(IrType.I32, Div(To(IrType.I64, R(_n)), I64(3)), IrConversion.Trap), "n / 3");
    yield return Row("no part of it in 32 bits", To(IrType.I32, Rem(R(_l), I64(4)), IrConversion.Trap), "static_cast<std::int32_t>(l % 4)");
    yield return Row("the remainder of what may be below zero", Bin(IrBinaryOp.Add, Rem(R(_n), I(8)), I(int.MaxValue - 7)), "(n % 8) + 2147483640");
    yield return Row("and one more", Bin(IrBinaryOp.Add, Rem(R(_n), I(8)), I(int.MaxValue - 6)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(n % 8) + 2147483641u)");
    yield return Row("the least remainder", Bin(IrBinaryOp.Add, Rem(R(_n), I(8)), I(int.MinValue + 7)), "(n % 8) - 2147483641");
    yield return Row("and one less", Bin(IrBinaryOp.Add, Rem(R(_n), I(8)), I(int.MinValue + 6)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(n % 8) - 2147483642u)");
    yield return Row("the largest quotient", Bin(IrBinaryOp.Add, Div(R(_n), I(2)), I(1 << 30)), "(n / 2) + 1073741824");
    yield return Row("and one more than it", Bin(IrBinaryOp.Add, Div(R(_n), I(2)), I((1 << 30) + 1)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(n / 2) + 1073741825u)");
  }

  /// <summary>Test design 1 to 5: the divisor decides, and the range of the result.</summary>
  [TestCaseSource(nameof(Divisions))]
  public void ADivision_IsTheOperatorWhereTheDivisorIsAConstantThatNeverTraps(IrExpr value, string text) {
    var module = new IrModule("Divided", [Function("f", value.Type, [_n, _u, _l, _w, _b], new IrReturn(value))]);
    Assert.That(CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain("return " + text));
  }

  /// <summary>Test design 1, 3 and 6: the values and the traps of .NET.</summary>
  private const string Program = """
    using System;
    public static class Divisors {
      public static int Words(int i) { return i / 7 * 100 + i % 7 + (i ^ int.MinValue) / 3 % 1000 + i % int.MinValue + i / -5; }
      public static int WithoutASign(int i) { var u = (uint)i * 0x9E3779B9u; return (int)(u / 10u % 1000u * 1000u + u % 10u + u / 4294967295u); }
      public static int Wide(int i) { var l = i * 1234567890123L; var w = (ulong)l; return (int)(l / 1000003L % 1000000L + l % -11L + l / 4294967296L + (long)(w % 97UL) + (long)(w / 18446744073709551615UL) + (long)(w >> 1) % 13L); }
      public static int Rounds(int i) { var s = new uint[] { 1, 2, 3, (uint)i }; for (var k = 0; k < 12; ++k) s[k % 4] += s[(k + 1) % 4] ^ (s[(k + 3) % 4] << k % 5); return (int)(s[0] ^ s[1] ^ s[2] ^ s[3]); }
      public static int Bytes(int i) { var b = (byte)i; var c = (sbyte)i; return b / 10 * 10000 + b % 10 * 1000 + c / 10 * 10 + c % 10; }
      public static int ByZero(int i) { try { return 100 / (i & 1) + i % 5; } catch (DivideByZeroException) { return -1; } }
    }
    """;

  private const string DotNet = """
    Words: -882 -880 -878 -875 -774 -772 305 880 1963413649
    WithoutASign: 0 576009 424002 1001 119009 696008 130001 152007 212001
    Wide: 0 234948 469789 704628 643991 878832 83609 -234783 1191459367
    Rounds: 7482484 16516715 5206414 12116173 21473633 25738140 176258655 -440487 -2130966933
    Bytes: 0 1001 2002 3003 7007 8008 77077 254999 1001
    ByZero: -1 101 -1 103 102 -1 102 99 98
    """;

  [Test, Category("Slow")]
  public void Divisions_GiveTheValuesOfDotNet([Values] CppStandard standard)
    => GivesTheValuesOfDotNet(Program, "divisors", DotNet, [0, 1, 2, 3, 7, 8, 77, -1, -2147483647], standard);

}
