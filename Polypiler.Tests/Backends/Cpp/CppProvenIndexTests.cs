using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Elements of a constant table and of a <c>std::array</c> at an index that is proven to be inside (#4128): the
/// subscript of C++, and <c>ply_at</c>, which tests the index, everywhere else.
/// </summary>
[TestFixture]
public sealed class CppProvenIndexTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _m = L("m", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _b = L("b", IrType.U8);
  private static readonly IrLocal _w = L("w", IrType.U64);
  private static readonly IrLocal _l = L("l", IrType.I64);
  private static readonly IrLocal _t = L("t", IrType.Bool);
  private static readonly IrLocal _v = L("v", IrType.Array(IrType.I32));
  private static readonly IrLocal _s = L("s", IrType.Array(IrType.I32));
  private static readonly IrLocal _f = L("f", IrType.Array(IrType.I32));
  private static readonly IrLocal[] _parameters = [_n, _u, _b, _w, _l, _t, _v];

  private static IrConvert To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new(type, value, contract);

  private static IrBinary And(IrExpr left, IrExpr right) => Bin(IrBinaryOp.And, left, right);

  private static IrBinary Low(int bits) => And(R(_n), I((1L << bits) - 1));

  private static IrBinary LowU(int bits) => And(R(_u), U((1UL << bits) - 1));

  /// <summary>A table <c>s</c> and an array <c>f</c> in the frame, both of eight numbers, and <c>m</c> from 0 to 7.</summary>
  private static IrStmt[] Within(params IrStmt[] rest) => [
    new IrDeclare(_s, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _s.Type, [.. Enumerable.Range(3, 8).Select(number => I(number))])),
    new IrDeclare(_f, new IrNewArray(_f.Type, I(8))),
    new IrDeclare(_m, Low(3)),
    .. rest
  ];

  private static string Text(IrType result, params IrStmt[] body) {
    var text = CppEmitter.Emit(new IrModule("Indexed", [Function("f", result, _parameters, body)])).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    return text[text.LastIndexOf("f(std::int32_t n", StringComparison.Ordinal)..];
  }

  private static string Load(IrLocal array, IrExpr index) => Text(IrType.I32, Within(new IrStore(R(_f), I(0), R(_n)), new IrReturn(new IrArrayLoad(R(array), index))));

  private static IEnumerable<TestCaseData> Indices() {
    static TestCaseData Row(string name, IrExpr index, string text) => new TestCaseData(index, text).SetArgDisplayNames(name);
    yield return Row("the first constant", I(0), "s[0]");
    yield return Row("the last constant", I(7), "s[7]");
    yield return Row("a constant behind the end", I(8), "ply_at(s, 8)");
    yield return Row("a constant below zero", I(-1), "ply_at(s, -1)");
    yield return Row("a variable", R(_m), "s[m]");
    yield return Row("one less", Bin(IrBinaryOp.Subtract, R(_m), I(1)), "ply_at(s, m - 1)");
    yield return Row("one more", Bin(IrBinaryOp.Add, R(_m), I(1)), "ply_at(s, m + 1)");
    yield return Row("turned around", Bin(IrBinaryOp.Subtract, I(7), R(_m)), "s[7 - m]");
    yield return Row("nothing known", R(_n), "ply_at(s, n)");
    yield return Row("a mask", Low(3), "s[n & 7]");
    yield return Row("a mask that is too wide", Low(4), "ply_at(s, n & 15)");
    yield return Row("a mask of unsigned bits", To(IrType.I32, LowU(3)), "s[u & 7u]");
    yield return Row("a remainder", To(IrType.I32, Bin(IrBinaryOp.Remainder, R(_u), U(8))), "s[u % 8u]");
    yield return Row("a byte that is too large", To(IrType.I32, R(_b)), "ply_at(s, static_cast<std::int32_t>(b))");
    yield return Row("a byte shifted", Bin(IrBinaryOp.ShiftRight, To(IrType.I32, R(_b)), I(5)), "s[static_cast<std::int32_t>(b) >> 5]");
    yield return Row("a byte shifted by one less", Bin(IrBinaryOp.ShiftRight, To(IrType.I32, R(_b)), I(4)), "ply_at(s, static_cast<std::int32_t>(b) >> 4)");
    yield return Row("the highest bits", To(IrType.I32, Bin(IrBinaryOp.ShiftRight, R(_u), I(29))), "s[u >> 29]");
    yield return Row("one more of the highest bits", To(IrType.I32, Bin(IrBinaryOp.ShiftRight, R(_u), I(28))), "ply_at(s, static_cast<std::int32_t>(u >> 28))");
    yield return Row("the highest bits of 64", To(IrType.I32, Bin(IrBinaryOp.ShiftRight, R(_w), I(61))), "s[w >> 61]");
    yield return Row("the highest bits with a sign", Bin(IrBinaryOp.ShiftRight, R(_n), I(29)), "ply_at(s, n >> 29)");
    yield return Row("a logical shift of what may be below zero", To(IrType.I32, Bin(IrBinaryOp.ShiftRightLogical, R(_n), I(31))), "ply_at(");
    yield return Row("a logical shift from zero on", Bin(IrBinaryOp.ShiftRightLogical, R(_m), I(1)), "s[");
    yield return Row("a shift by what is no constant", Bin(IrBinaryOp.ShiftRight, To(IrType.I32, R(_b)), R(_m)), "ply_at(s, static_cast<std::int32_t>(b) >> m)");
    yield return Row("a count of the width is none", Bin(IrBinaryOp.ShiftRight, Low(4), I(32)), "ply_at(");
    yield return Row("a shift to the left", Bin(IrBinaryOp.ShiftLeft, Low(1), I(2)), "s[");
    yield return Row("a shift to the left that is too far", Bin(IrBinaryOp.ShiftLeft, Low(1), I(3)), "ply_at(");
    yield return Row("a shift to the left that loses bits", To(IrType.I32, And(To(IrType.U32, Bin(IrBinaryOp.ShiftLeft, R(_n), I(3))), U(7))), "s[");
    yield return Row("a shift of a bit out of the type", Bin(IrBinaryOp.ShiftLeft, Low(1), I(31)), "ply_at(");
    yield return Row("bits put together", Bin(IrBinaryOp.Or, Low(2), I(4)), "s[");
    yield return Row("bits put together, too many", Bin(IrBinaryOp.Or, Low(2), I(8)), "ply_at(");
    yield return Row("bits turned", Bin(IrBinaryOp.Xor, R(_m), I(5)), "s[m ^ 5]");
    yield return Row("bits turned with what may be below zero", Bin(IrBinaryOp.Xor, R(_m), I(-1)), "ply_at(s, m ^ -1)");
    yield return Row("bits turned of two numbers", Bin(IrBinaryOp.Xor, R(_m), R(_n)), "ply_at(s, m ^ n)");
    yield return Row("a quotient", Bin(IrBinaryOp.Divide, Low(4), I(2)), "s[");
    yield return Row("a quotient that is too large", Bin(IrBinaryOp.Divide, Low(5), I(2)), "ply_at(");
    yield return Row("a quotient by zero", Bin(IrBinaryOp.Divide, Low(3), I(0)), "ply_at(");
    yield return Row("a quotient of what may be below zero", Bin(IrBinaryOp.Divide, R(_n), I(int.MaxValue)), "ply_at(");
    yield return Row("a choice", new IrConditional(R(_t), R(_m), I(3)), "s[t ? m : 3]");
    yield return Row("a choice with one outside", new IrConditional(R(_t), R(_m), I(8)), "ply_at(s, t ? m : 8)");
    yield return Row("64 bits in 32", To(IrType.I32, Bin(IrBinaryOp.Add, And(To(IrType.I64, R(_m)), I64(3)), I64(4)), IrConversion.Trap), "s[");
    yield return Row("64 bits with a sign", To(IrType.I32, R(_l), IrConversion.Trap), "ply_at(s, l)");
    yield return Row("64 bits without a sign", To(IrType.I32, R(_w), IrConversion.Trap), "ply_at(s, w)");
    yield return Row("64 bits cut to 32", To(IrType.I32, R(_l)), "ply_at(s, static_cast<std::int32_t>(l))");
    yield return Row("a cut to a byte below", To(IrType.I32, To(IrType.U8, R(_m))), "s[");
    yield return Row("a cut to a byte that loses bits", To(IrType.I32, To(IrType.U8, R(_n))), "ply_at(s, static_cast<std::int32_t>(static_cast<std::uint8_t>(n)))");
  }

  /// <summary>Test design 1 to 4: the index decides, on the last element, one behind it and one in front of the first.</summary>
  [TestCaseSource(nameof(Indices))]
  public void AnElementOfATable_IsASubscriptWhereTheIndexIsInside(IrExpr index, string text) => Assert.That(Load(_s, index), Does.Contain("return " + text));

  /// <summary>Test design 5: the ways an element is worked with.</summary>
  [Test]
  public void AnElementOfTheFrame_IsASubscriptWhereverItStands() {
    string Body(params IrStmt[] body) => Text(IrType.Void, Within([.. body, new IrExprStmt(new IrArrayLoad(R(_f), R(_n)))]));
    var element = new IrArrayLoad(R(_f), R(_m));
    Assert.Multiple(() => {
      Assert.That(Load(_f, R(_m)), Does.Contain("return f[m];"));
      Assert.That(Body(new IrStore(R(_f), R(_m), R(_n))), Does.Contain("  f[m] = n;\n"));
      Assert.That(Body(new IrStore(R(_f), R(_m), Bin(IrBinaryOp.Xor, element, R(_n)))), Does.Contain("  f[m] ^= n;\n"));
      Assert.That(Body(new IrStore(R(_f), R(_n), I(3))), Does.Contain("  ply_at(f, n) = 3;\n"));
      Assert.That(Body(new IrExprStmt(new IrStep(element, true, true, false))), Does.Contain("(f[m])"));
    });
  }

  /// <summary>Test design 6: an array others hold, whose length nothing shows.</summary>
  [Test]
  public void AnElementOfAVector_KeepsItsTest() => Assert.That(Load(_v, R(_m)), Does.Contain("return ply_at(v, m);"));

  /// <summary>Test design 6: where the state in front of the statement does not hold.</summary>
  [Test]
  public void AnIndexThatIsWrittenBesideIt_KeepsItsTest() {
    var element = new IrArrayLoad(R(_s), R(_m));
    var step = new IrStep(R(_m), true, true, false);
    Assert.Multiple(() => {
      Assert.That(Text(IrType.I32, Within(new IrReturn(Bin(IrBinaryOp.Add, step, element)))), Does.Contain("ply_at(s, m)"));
      Assert.That(Text(IrType.Void, Within(new IrStore(R(_f), step, element), new IrExprStmt(element))), Does.Contain("ply_at(s, m)"));
      Assert.That(Text(IrType.Void, Within(new IrWhile(Bin(IrBinaryOp.Less, element, R(_n)), Block(new IrAssign(_m, R(_n)))))), Does.Contain("while (ply_at(s, m) < n)"));
    });
  }

  /// <summary>Test design 7: an index counts by its identity, and has to be inside in every place it stands in.</summary>
  [Test]
  public void AnIndexInTwoPlaces_IsInsideInBoth([Values] bool isProvenFirst) {
    var index = R(_m);
    IrStmt[] Use(IrExpr value) => [new IrAssign(_m, value), new IrExprStmt(new IrArrayLoad(R(_v), index))];
    bool IsInside(int length, params IrStmt[] body) => new CppProvenRanges(new("M", [Function("f", IrType.Void, _parameters, [new IrDeclare(_m, I(0)), .. body])])).IsInside(index, length);
    IrStmt[] both = isProvenFirst ? [.. Use(I(7)), .. Use(I(8))] : [.. Use(I(8)), .. Use(I(7))];
    Assert.That(IsInside(9, both), Is.True);
    Assert.That(IsInside(8, both), Is.False);
    Assert.That(IsInside(8, Use(I(7))), Is.True);
    Assert.That(IsInside(9, isProvenFirst ? [.. Use(I(7)), .. Use(R(_n))] : [.. Use(R(_n)), .. Use(I(7))]), Is.False);
    Assert.That(IsInside(9), Is.False, "an index nobody showed");
    Assert.That(IsInside(9, new IrIf(Bin(IrBinaryOp.Greater, R(_m), I(3)), Block(new IrExprStmt(new IrArrayLoad(R(_v), index))), null)), Is.False, "never reached");
  }

  /// <summary>Test design 1, 5, 6 and 8: every way to an element, with the values and the traps of .NET.</summary>
  private const string Program = """
    using System;
    using System.Collections.Generic;
    public static class Indices {
      private static readonly byte[] S = { 7, 1, 5, 3, 6, 0, 2, 4, 15, 9, 13, 11, 14, 8, 10, 12 };
      private static readonly ulong[] T = { 11, 22, 33, 44, 55, 66, 77, 88 };
      private static void Bump(ref uint x, uint by) { x = x * 3 + by; }
      private static uint[] Pair(uint x) { var r = new uint[2]; r[0] = x >> 4; r[1] = x & 15; return r; }
      public static int Table(int i) { var x = (uint)i * 0x91000003u; return S[x >> 28] * 10000 + S[(x >> 1) & 15] * 100 + S[(byte)x >> 4] + S[x % 16] * 7 + S[x / 0x10000000]; }
      public static int WithASign(int i) { return S[(i >> 3) & 15] * 100 + S[(i & 3) << 2] + S[(i & 7) | 8] * 3 + S[(i & 9) ^ 6]; }
      public static int Wide(int i) { var l = (long)i * 1234567890123L; var u = (ulong)l; return (int)(T[u >> 61] * 100 + T[l & 7] + T[(u >> 7) & 7]); }
      public static int Frame(int i) { var w = new uint[8]; for (var k = 0; k < 8; ++k) w[k] = S[k + 8] + (uint)i; for (var k = 7; k > 0; --k) w[k] ^= w[k - 1] << 1; for (var k = 0; k < 4; ++k) { w[2 * k]++; w[2 * k + 1] += w[7 - k]; } var s = 0u; for (var k = 0; k < 8; ++k) s = s * 5 + w[k]; return (int)(s & 0xFFFFFF); }
      public static int Referred(int i) { var w = new uint[4]; for (var k = 0; k < 6; ++k) Bump(ref w[k & 3], (uint)(i + k)); return (int)((w[0] * 1000 + w[1] * 100 + w[2] * 10 + w[3]) & 0xFFFFFF); }
      public static int Rows(int i) { var r = new uint[3][]; for (var k = 0; k < 3; ++k) r[k] = Pair((uint)(i + 20 * k)); var s = 0u; for (var k = 0; k < 3; ++k) for (var j = 0; j < 2; ++j) s = s * 16 + r[k][j]; return (int)(s & 0xFFFFFF); }
      public static int Listed(int i) { var l = new List<int> { 5, 6, 7, i }; for (var k = 1; k < 4; ++k) l[k] += l[k - 1] * 2; return l[i & 3] * 100 + l[3]; }
      public static int InOrder(int i) { var n = i & 3; var w = new int[8]; w[n] = 5; w[n++] += n * 10; w[n] = n++ + 50; var r = new[] { new[] { 1, 2, 3, 4, 5 }, new[] { 6, 7, 8, 9, 10 }, new[] { 11, 12, 13, 14, 15 }, new[] { 16, 17, 18, 19, 20 } }; var m = i & 3; r[m++][m] += 100; var s = 0; foreach (var x in r) foreach (var y in x) s = s * 3 + y; return (w[n - 1] * 1000 + w[n - 2] * 100 + s) & 0xFFFFFF; }
      public static int Closed(int i) { var k = i & 7; var w = new int[8]; w[k] = 3; Action f = () => { k += 5; }; f(); try { w[k] += 40; } catch (IndexOutOfRangeException) { return -k; } return k * 100 + w[k]; }
      public static int Outside(int i) { try { var w = new int[8]; for (var k = 0; k <= i; ++k) w[k] = k + 40; return w[i]; } catch (IndexOutOfRangeException) { return -1; } }
      public static int OneOutside(int i) { try { var x = (uint)i * 0x1FFFFFFFu; return S[(x >> 27) & 31]; } catch (IndexOutOfRangeException) { return -2; } }
    }
    """;

  private const string DotNet = """
    Table: 70763 90137 50326 110681 121313 151521 90347 21070 10129
    WithASign: 754 737 756 751 754 162 942 1262 737
    Wide: 1122 1166 1221 1177 1210 1166 1221 8943 3366
    Frame: 2115559 2520581 2502383 2515225 3719529 3860727 15963853 1986041 2520581
    Referred: 4823 9234 13645 18056 35700 40111 344470 412 9234
    Rows: 5160 70953 136746 202539 465711 531504 5071221 16716583 70953
    Listed: 578 1679 3980 8181 8585 586 1755 7777 -2147481969
    InOrder: 1352250 709546 14749210 14678410 14678410 1352250 709546 14678410 709546
    Closed: 540 640 740 -8 -12 540 -10 -12 640
    Outside: 40 41 42 43 47 -1 -1 -1 -1
    OneOutside: 7 3 4 11 -2 -2 -2 -2 -2
    """;

  [Test, Category("Slow")]
  public void EveryWayToAnElement_GivesTheValuesOfDotNet([Values] CppStandard standard)
    => GivesTheValuesOfDotNet(Program, "indices", DotNet, [0, 1, 2, 3, 7, 8, 77, -1, -2147483647], standard);

}
