using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The integer constants of a module where C++ looks at a number: the length of an array in the frame (#4131), the end of a
/// loop and a divisor (#4189). They say what their numbers say, and the C++ keeps their names.
/// </summary>
[TestFixture]
public sealed class CppNamedNumberTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _l = L("l", IrType.I64);
  private static readonly IrLocal _w = L("w", IrType.U64);
  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));

  private static readonly IrModuleConst _none = new("NONE", IrType.I32, [0]);
  private static readonly IrModuleConst _less = new("LESS", IrType.I32, [-3]);
  private static readonly IrModuleConst _back = new("BACK", IrType.I32, [-1]);
  private static readonly IrModuleConst _seven = new("SEVEN", IrType.I32, [7]);
  private static readonly IrModuleConst _size = new("SIZE", IrType.I32, [8]) { IsPublic = true };
  private static readonly IrModuleConst _nine = new("NINE", IrType.I32, [9]);
  private static readonly IrModuleConst _page = new("PAGE", IrType.I32, [1024]);
  private static readonly IrModuleConst _most = new("MOST", IrType.I32, [int.MaxValue]);
  private static readonly IrModuleConst _small = new("SMALL", IrType.U8, [8]);
  private static readonly IrModuleConst _bits = new("BITS", IrType.U32, [uint.MaxValue]);
  private static readonly IrModuleConst _wide = new("WIDE", IrType.I64, [4294967304]);
  private static readonly IrModuleConst _tall = new("TALL", IrType.U64, [-1]);
  private static readonly IrModuleConst _real = new("REAL", IrType.F64, [BitConverter.DoubleToInt64Bits(8.0)]);
  private static readonly IrModuleConst _single = new("SINGLE", IrType.Array(IrType.I32), [8]);
  private static readonly IrModuleConst[] _constants = [_none, _less, _back, _seven, _size, _nine, _page, _most, _small, _bits, _wide, _tall, _real, _single];

  private static IrConstRef Name(IrModuleConst constant) => new(constant);

  private static IrConvert To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new(type, value, contract);

  private static string Text(IrType result, params IrStmt[] body) {
    var module = new IrModule("Named", [Function("f", result, [_n, _u, _l, _w], body)]) { Constants = _constants };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
  }

  private static TestCaseData Row(string name, IrExpr value, string text) => new TestCaseData(value, text).SetArgDisplayNames(name);

  private static IEnumerable<TestCaseData> Lengths() {
    static string Frame(string length) => $"  std::array<std::int32_t, {length}> a{{}};\n";
    static string Tested(string length) => $"  std::vector<std::int32_t> a = ply_new_array<std::int32_t>({length});\n";
    static string Heap(string length) => $"  std::vector<std::int32_t> a({length});\n";
    yield return Row("a constant", Name(_size), Frame("ply_c_size"));
    yield return Row("a literal", I(8), Frame("8"));
    yield return Row("zero", Name(_none), Heap("ply_c_none"));
    yield return Row("below zero", Name(_less), Tested("ply_c_less"));
    yield return Row("one", Bin(IrBinaryOp.Subtract, Name(_size), Name(_seven)), Frame("ply_c_size - ply_c_seven"));
    yield return Row("the most a frame takes", Name(_page), Frame("ply_c_page"));
    yield return Row("one more", Bin(IrBinaryOp.Add, Name(_page), I(1)), Heap("ply_c_page + 1"));
    yield return Row("a product", Bin(IrBinaryOp.Multiply, I(2), Name(_size)), Frame("2 * ply_c_size"));
    yield return Row("a quotient", Bin(IrBinaryOp.Divide, Name(_nine), Name(_seven)), Frame("ply_c_nine / ply_c_seven"));
    yield return Row("a quotient by zero", Bin(IrBinaryOp.Divide, Name(_nine), Name(_none)), Tested("ply_div<std::int32_t>(ply_c_nine, ply_c_none)"));
    yield return Row("a remainder", Bin(IrBinaryOp.Remainder, Name(_nine), Name(_size)), "std::vector<std::int32_t> a(");
    yield return Row("a shift", Bin(IrBinaryOp.ShiftRight, Name(_size), I(1)), Frame("(ply_c_size >> 1)"));
    yield return Row("a mask", Bin(IrBinaryOp.And, Name(_nine), I(8)), "std::vector<std::int32_t> a(");
    yield return Row("a byte", To(IrType.I32, Name(_small)), Frame("static_cast<std::int32_t>(ply_c_small)"));
    yield return Row("a sum that overflows", Bin(IrBinaryOp.Add, Name(_most), Name(_most)), "std::vector<std::int32_t> a = ");
    yield return Row("bits that get lost", To(IrType.I32, Name(_wide)), "std::vector<std::int32_t> a = ");
    yield return Row("a conversion that may trap", To(IrType.I32, Name(_wide), IrConversion.Trap), "std::vector<std::int32_t> a = ");
    yield return Row("a floating-point number", To(IrType.I32, Name(_real), IrConversion.Saturate), "std::vector<std::int32_t> a = ");
    yield return Row("an element of a table", new IrArrayLoad(Name(_single), I(0)), "std::vector<std::int32_t> a = ");
    yield return Row("a parameter in it", Bin(IrBinaryOp.And, R(_n), Name(_size)), Heap("n & ply_c_size"));
  }

  /// <summary>Test design of #4131, 1, 2, 4 and 5: the length decides, and is written as the source names it.</summary>
  [TestCaseSource(nameof(Lengths))]
  public void ANewArray_IsInTheFrameWhereItsLengthIsMadeOfConstants(IrExpr length, string text)
    => Assert.That(Text(IrType.I32, new IrDeclare(_a, new IrNewArray(_a.Type, length)), new IrStore(R(_a), I(0), I(5)), new IrReturn(new IrArrayLoad(R(_a), R(_n)))), Does.Contain(text));

  /// <summary>Test design of #4131, 1: a shift to the right is a call in C++17, so the type has its number there.</summary>
  [TestCase(CppStandard.Cpp17, "std::array<std::int32_t, 4> a{};")]
  [TestCase(CppStandard.Cpp20, "std::array<std::int32_t, (ply_c_size >> 1)> a{};")]
  public void ALengthThatIsAShift_IsNamedWhereTheOperatorIsDefined(CppStandard standard, string text) {
    var function = Function("f", IrType.I32, [_n], new IrDeclare(_a, new IrNewArray(_a.Type, Bin(IrBinaryOp.ShiftRight, Name(_size), I(1)))), new IrReturn(new IrArrayLoad(R(_a), R(_n))));
    var files = CppEmitter.Emit(new("Named", [function]) { Constants = [_size] }, AllProfiles.Single(profile => profile.Standard == standard), null);
    Assert.That(files.Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(text));
  }

  private static IEnumerable<TestCaseData> Divisions() {
    static IrBinary Rem(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Remainder, left, right);
    static IrBinary Div(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Divide, left, right);
    yield return Row("a remainder", Rem(R(_n), Name(_size)), "n % ply_c_size;");
    yield return Row("a quotient", Div(R(_n), Name(_size)), "n / ply_c_size;");
    yield return Row("by a number below minus one", Div(R(_n), Name(_less)), "n / ply_c_less;");
    yield return Row("by zero", Div(R(_n), Name(_none)), "ply_div<std::int32_t>(n, ply_c_none);");
    yield return Row("by minus one", Rem(R(_n), Name(_back)), "ply_rem<std::int32_t>(n, ply_c_back);");
    yield return Row("by a byte", Rem(R(_n), To(IrType.I32, Name(_small))), "n % static_cast<std::int32_t>(ply_c_small);");
    yield return Row("unsigned", Rem(R(_u), Name(_bits)), "u % ply_c_bits;");
    yield return Row("64 bits", Rem(R(_l), Name(_wide)), "l % ply_c_wide;");
    yield return Row("64 bits by fewer", Rem(R(_l), To(IrType.I64, Name(_size))), "l % static_cast<std::int64_t>(ply_c_size);");
    yield return Row("64 bits unsigned by the largest number", Div(R(_w), Name(_tall)), "w / ply_c_tall;");
    yield return Row("by one that loses bits", Rem(R(_n), To(IrType.I32, Name(_wide))), "ply_rem<std::int32_t>(n, static_cast<std::int32_t>(ply_c_wide));");
    yield return Row("by a parameter", Rem(R(_n), R(_n)), "ply_rem<std::int32_t>(n, n);");
    yield return Row("the range of a remainder", Bin(IrBinaryOp.Add, Rem(R(_n), Name(_size)), I(int.MaxValue - 7)), "(n % ply_c_size) + 2147483640;");
    yield return Row("and one more", Bin(IrBinaryOp.Add, Rem(R(_n), Name(_size)), I(int.MaxValue - 6)), "static_cast<std::uint32_t>(n % ply_c_size) + 2147483641u");
    yield return Row("the range of a quotient", Bin(IrBinaryOp.Add, Div(R(_n), Name(_size)), I(1 << 30)), "(n / ply_c_size) + 1073741824;");
    yield return Row("a shift by a constant", Bin(IrBinaryOp.ShiftLeft, R(_u), Name(_size)), "u << ply_c_size;");
    yield return Row("a shift by the width or more", Bin(IrBinaryOp.ShiftLeft, R(_u), Name(_page)), "u << (ply_c_page & 31);");
  }

  /// <summary>Test design of #4189, 1, 3, 4 and 5: the divisor decides, and what it says of the result.</summary>
  [TestCaseSource(nameof(Divisions))]
  public void AnOperationWithAConstant_IsTheOperatorWhereItNeverTraps(IrExpr value, string text) => Assert.That(Text(value.Type, new IrReturn(value)), Does.Contain(text));

  /// <summary>Test design of #4189, 2: a counter below a constant, one below, at and above the number of elements.</summary>
  [TestCase(7, true)]
  [TestCase(8, true)]
  [TestCase(9, false)]
  public void ACounterBelowAConstant_IsInsideWhereTheConstantIsNoLargerThanTheArray(int end, bool isInside) {
    var constant = _constants.Single(candidate => candidate.Type == IrType.I32 && candidate.Values is [var value] && value == end);
    var text = Text(IrType.I32,
      new IrDeclare(_a, new IrNewArray(_a.Type, Name(_size))),
      new IrDeclare(_k, I(0)),
      new IrWhile(Bin(IrBinaryOp.Less, R(_k), Name(constant)), Block(new IrBlock([new IrStore(R(_a), R(_k), R(_n))]), new IrAssign(_k, Bin(IrBinaryOp.Add, R(_k), I(1))))),
      new IrReturn(new IrArrayLoad(R(_a), R(_n))));
    Assert.That(text, Does.Contain(isInside ? " a[k] = n;" : " ply_at(a, k) = n;").And.Contain($"ply_c_{constant.Name.ToLowerInvariant()}"));
  }

  /// <summary>Test design of #4131, 4, and of #4189, 5: a number is one of an integer type that is no enum, a table is none.</summary>
  [Test]
  public void ANumber_IsAConstantOfAnIntegerType() {
    var kind = new IrEnumType("Kind", IrType.I32, [new("Low", 3)]);
    Assert.Multiple(() => {
      Assert.That(CppNamedNumbers.Of(Name(_size)), Is.EqualTo((Int128)8));
      Assert.That(CppNamedNumbers.Of(Name(_tall)), Is.EqualTo((Int128)ulong.MaxValue));
      Assert.That(CppNamedNumbers.Of(I(-4)), Is.EqualTo((Int128)(-4)));
      Assert.That(CppNamedNumbers.Of(To(IrType.U8, Name(_size))), Is.EqualTo((Int128)8));
      Assert.That(CppNamedNumbers.Of(To(IrType.U8, Name(_page))), Is.Null);
      Assert.That(CppNamedNumbers.Of(To(IrType.I32, R(_n))), Is.Null);
      Assert.That(CppNamedNumbers.Of(Name(new("KIND", IrType.Enum(kind), [3]))), Is.Null);
      Assert.That(CppNamedNumbers.Of(Name(_single)), Is.Null);
      Assert.That(CppNamedNumbers.Of(Name(_real)), Is.Null);
      Assert.That(CppNamedNumbers.Of(B(true)), Is.Null);
    });
  }

  /// <summary>A function that names no number is looked at as it is; the names in another one go, those of tables stay.</summary>
  [Test]
  public void AFunction_IsLookedAtWithTheNumbers() {
    var plain = Function("f", IrType.I32, [_n], new IrReturn(new IrArrayLoad(Name(_single), R(_n))));
    var named = Function("f", IrType.I32, [_n], new IrReturn(new IrArrayLoad(Name(_single), Bin(IrBinaryOp.And, R(_n), Name(_seven)))));
    var written = CppNamedNumbers.Written(named);
    Assert.Multiple(() => {
      Assert.That(CppNamedNumbers.Written(plain), Is.SameAs(plain));
      Assert.That(IrTree.Nodes(written.Body).OfType<IrConstRef>().Select(node => node.Constant.Name), Is.EqualTo(new[] { "SINGLE" }));
      Assert.That(IrTree.Nodes(written.Body).OfType<IrConst>().Single().Value, Is.EqualTo(7));
    });
  }

  /// <summary>Test design of #4131, 1, 3 and 6, and of #4189, 1, 6 and 7: the values and the traps of .NET.</summary>
  private const string Program = """
    using System;
    public static class Named {
      private static readonly int Size = 8;
      private static readonly int Less = -3;
      private static readonly int Three = 3;
      private static readonly uint Ten = 10u;
      private static readonly long Wide = 1000003L;
      private static readonly long Tall = 4294967296L;
      private static readonly ulong Mask = 61UL;
      private static readonly byte Small = 5;
      private static readonly int MinusOne = -1;
      private static readonly int Zero = 0;
      private static int[] Give(int i) { var a = new int[Size]; for (var k = 0; k < Size; ++k) a[k] = k * i; return a; }
      private static void Turn(int[] a) { var t = new int[Size]; for (var k = 0; k < Size; ++k) t[k] = a[(k + Three) % Size]; for (var k = 0; k < Size; ++k) a[k] = t[k] ^ k; }
      public static int Rounds(int i) { var s = Give(i); Turn(s); Turn(s); var sum = 0; foreach (var x in s) sum = sum * 3 + x; return sum & 0xFFFFFF; }
      public static int Computed(int i) { var a = new int[Size * 2 + 1]; var b = new uint[Size >> 1]; var c = new byte[Size / Three]; a[Size * 2] = i; b[Three] = (uint)i; c[1] = (byte)i; return a[16] / 3 + (int)(b[3] >> 4) + c[1] + a.Length * 100 + b.Length * 10 + c.Length; }
      public static int Quotients(int i) { var u = (uint)i; var l = i * 1234567890123L; return i / Three % 1000 + i % Less * 1000 + i / Less % 100 + (int)(u % Ten) + (int)(l / Wide % 1000L) + (int)(l % Wide) + (int)(l / Tall % 97L) + (int)((ulong)l % Mask) + i % Small; }
      public static int Trapping(int i) { try { return (i & 1) == 0 ? 7 / Zero : i % MinusOne; } catch (DivideByZeroException) { return -5; } catch (OverflowException) { return -6; } }
      public static int Shifted(int i) { var w = new uint[Size]; for (var k = 0; k < Size; ++k) w[k] = (uint)i << (k * Three) | (uint)i >> Size; return (int)((w[1] ^ w[7] ^ w[i & (Size - 1)]) & 0xFFFFFF); }
      public static int OneTooFar(int i) { var a = new int[Size]; try { for (var k = 0; k <= Size; ++k) a[k] = i + k; } catch (IndexOutOfRangeException) { return a[7] & 0xFFFF; } return -1; }
      public static int NoLength(int i) { try { var a = new int[Less]; return a.Length; } catch (OverflowException) { return i & 7; } }
      public static int Empty(int i) { var a = new int[Zero]; return a.Length + (i & 3); }
      public static int Unknown(int i) { var a = new int[(i & 3) + Size]; for (var k = 0; k < Size; ++k) a[k] = k + (i & 15); return a[a.Length - 1] * 10 + a[7]; }
      public static int Rows(int i) { var r = new[] { new int[Size], new int[Size], new int[Size] }; for (var k = 0; k < Three * Size; ++k) r[k / Size][k % Size] = k ^ i; return (r[2][7] + r[0][i & 7] * 100) & 0xFFFFFF; }
      public static int Stacked(int i) { Span<int> a = stackalloc int[Size]; for (var k = 0; k < Size; ++k) a[k] = k * k; return a[i & 7] + a.Length; }
      private static Func<int, int> Make() => x => { var a = new int[Size]; a[x & 7] = Size; return a[3] + x % Size; };
      public static int Closed(int i) => Make()(i) * 10 + Make()(3);
    }
    """;

  private const string DotNet = """
    Rounds: 12464 14508 43368 51316 130052 159696 1418332 16760036 14508
    Computed: 1742 1743 1744 1746 1751 1752 1848 268437452 -581608411
    Quotients: 0 188143 375128 560114 307049 494095 357668 -188060 772625
    Trapping: -5 0 -5 0 0 -5 0 0 0
    Shifted: 0 2097152 4194448 6293016 56 72 8815208 16777215 10485760
    OneTooFar: 7 8 9 10 14 15 84 6 8
    NoLength: 0 1 2 3 7 0 5 7 1
    Empty: 0 1 2 3 3 0 1 3 1
    Unknown: 77 8 9 10 14 165 20 22 8
    Rows: 23 22 21 20 16 831 7290 16776392 22
    Stacked: 8 9 12 17 57 8 33 57 9
    Closed: 11 21 31 121 81 11 61 1 -59
    """;

  [Test, Category("Slow")]
  public void NamedNumbers_GiveTheValuesOfDotNet([Values] CppStandard standard)
    => GivesTheValuesOfDotNet(Program, "named", DotNet, [0, 1, 2, 3, 7, 8, 77, -1, -2147483647], standard);

  /// <summary>The declaration of a constant names its type, so that its number has no cast (#3595).</summary>
  [Test]
  public void AConstantOfABytesType_IsDeclaredWithItsNumber()
    => Assert.That(Text(IrType.U8, new IrReturn(Name(_small))), Does.Contain("const std::uint8_t ply_c_small = 8u;"));

}
