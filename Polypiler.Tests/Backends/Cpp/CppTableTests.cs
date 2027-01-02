using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The tables of a C++ program (#3351): an array of numbers that is only read is a <c>constexpr std::array</c>,
/// one with any other use stays a <c>std::vector</c>, and both give the values of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppTableTests {

  private const string OnlyRead = """
    using System;
    public enum Kind { None, Low = 3, High = 9 }
    public static class Tables {
      private static readonly uint[] Consts = { 7u, 11u, 13u, uint.MaxValue };
      private static readonly byte[] Bytes = { 0, 128, 255 };
      private static readonly sbyte[] Signed = { -128, 0, 127 };
      private static readonly short[] Shorts = { short.MinValue, -1, short.MaxValue };
      private static readonly ulong[] Wide = { 0, ulong.MaxValue, 1ul << 63 };
      private static readonly long[] Long = { long.MinValue, -1, long.MaxValue };
      private static readonly Kind[] Kinds = { Kind.Low, Kind.High, (Kind)5 };
      private static readonly double[] Reals = { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0, double.Epsilon, 0.1 };
      private static readonly float[] Singles = { float.NaN, float.MaxValue, -0.0f, 0.1f };
      private static readonly long[] Empty = { };
      private static readonly int[] One = { 42 };
      private static readonly uint[] Viewed = { 7u, 11u, 13u };
      public static uint Constant(int i) => Consts[i];
      public static int EightBits(int i) => Bytes[i];
      public static int SignedByte(int i) => Signed[i];
      public static int SixteenBits(int i) => Shorts[i];
      public static ulong WideAt(int i) => Wide[i];
      public static long Largest(int i) => Long[i];
      public static int Member(int i) => (int)Kinds[i];
      public static long Real(int i) => BitConverter.DoubleToInt64Bits(Reals[i]) == BitConverter.DoubleToInt64Bits(double.NaN) ? 1 : BitConverter.DoubleToInt64Bits(Reals[i]);
      public static int Single(int i) => float.IsNaN(Singles[i]) ? 1 : BitConverter.SingleToInt32Bits(Singles[i]);
      public static int Lengths(int i) => Empty.Length * 10 + One.Length + One[i];
      public static int Variable(int i) { int[] t = { 1, 2, int.MinValue }; return t[i] ^ t.Length; }
      public static int Loop(int i) { int[] t = { 1, 2, 3 }; foreach (var x in t) i += x; return i; }
      public static int Copied(int i) { int[] t = { 1, 2, 3 }; var d = new int[4]; Array.Copy(t, i, d, 1, 2); return d[0] + 10 * d[1] + 100 * d[2] + 1000 * d[3]; }
      public static int CopiedConstant(int i) { var d = new int[2]; Array.Copy(One, i, d, 1, 1); return d[0] + 10 * d[1]; }
      public static int CopiedTo(int i) { int[] t = { 1, 2, 3 }; var d = new int[4]; Array.Copy(t, 0, d, i, 3); return d[0] + 10 * d[1] + 100 * d[2] + 1000 * d[3]; }
      public static int CopiedLength(int i) { int[] t = { 1, 2, 3 }; var d = new int[4]; Array.Copy(t, 0, d, 0, i); return d[0] + 10 * d[1] + 100 * d[2] + 1000 * d[3]; }
      public static int View(int i) { int[] t = { 1, 2, 3 }; ReadOnlySpan<int> v = t; return v[i] + v.Length; }
      public static int CopiedView(int i) { int[] t = { 1, 2, 3 }; ReadOnlySpan<int> v = t; var d = v.ToArray(); d[0] = 9; return d[i] + 10 * t[0]; }
      public static int CopiedSlice(int i) { int[] t = { 1, 2, 3 }; ReadOnlySpan<int> v = t; var d = v.Slice(i).ToArray(); return d.Length + 10 * d[0]; }
      public static int CopiedConstantView(int i) { var d = new ReadOnlySpan<uint>(Viewed).ToArray(); d[0] = 1u; return (int)(d[i] + Viewed[0]); }
      public static int InClosure(int i) { Func<int, int> f = x => { int[] t = { 5, 6, 7 }; return t[x]; }; return f(i) + f(0); }
    }
    """;

  private const string Changed = """
    using System;
    public static class Changed {
      private static uint[] _global = { 1u, 2u, 3u };
      private static readonly string[] Names = { "a", "bc", "def" };
      private static int Take(int[] a, int i) => ++a[i];
      private static int[] Give() { int[] t = { 1, 2, 3 }; return t; }
      private static Func<int, int> Make(int more) { int[] t = { 1, 2, 3 }; return x => t[x] + more; }
      public static uint Global(int i) { _global[i] += 5u; return _global[i]; }
      public static int Text(int i) => Names[i].Length;
      public static int Stored(int i) { int[] t = { 1, 2, 3 }; t[1] = 7; return t[i]; }
      public static int Stepped(int i) { int[] t = { 1, 2, 3 }; var a = t[1]++; return t[i] + a; }
      public static int Second(int i) { int[] t = { 1, 2, 3 }; var u = t; u[0] = 9; return t[i]; }
      public static int Assigned(int i) { int[] t = { 1, 2, 3 }; if (i > 0) t = new int[] { 4, 5, 6 }; return t[i]; }
      public static int Passed(int i) { int[] t = { 1, 2, 3 }; return Take(t, i) + Take(t, 0); }
      public static int Returned(int i) => Give()[i];
      public static int Captured(int i) => Make(i)(i);
      public static int Mixed(int i) { int[] t = { 1, i, 3 }; return t[i]; }
      public static int Target(int i) { int[] t = { 1, 2, 3 }; Array.Copy(new[] { 8, 9 }, 0, t, 0, 2); return t[i]; }
      public static int Written(int i) { int[] t = { 1, 2, 3 }; Span<int> v = t; v[0] = 6; return t[i]; }
    }
    """;

  private const string RowsOnlyRead = """
    using System;
    public enum Kind { None, Low = 3, High = 9 }
    public static class Rows {
      private static readonly uint[][] Words = { new uint[] { 7u, 11u, uint.MaxValue }, new uint[] { 17u, 19u, 23u } };
      private static readonly byte[][][] Deep = { new byte[][] { new byte[] { 1, 2 }, new byte[] { 3, 4 } }, new byte[][] { new byte[] { 5, 6 }, new byte[] { 7, 255 } }, new byte[][] { new byte[] { 9, 10 }, new byte[] { 11, 12 } } };
      private static readonly Kind[][] Kinds = { new Kind[] { Kind.Low, (Kind)5 } };
      private static readonly double[][] Reals = { new double[] { -0.0 }, new double[] { 0.1 } };
      private static readonly long[][] Bare = { new long[] { }, new long[] { } };
      public static uint First(int i) => Words[i][2];
      public static uint Second(int i) => Words[1][i];
      public static uint Both(int i) => Words[i][i];
      public static int Deepest(int i) => Deep[i][1][0] + 16 * Deep[2][i][1] + 4096 * Deep[1][0][i];
      public static int Member(int i) => (int)Kinds[0][i];
      public static long Real(int i) => BitConverter.DoubleToInt64Bits(Reals[i][0]);
      public static int Lengths(int i) => Words.Length + 10 * Words[i].Length + 100 * Deep[0].Length + 1000 * Deep[i][i].Length + 10000 * Bare.Length + 100000 * Bare[1].Length;
      public static uint Row(int i) { var row = Words[i]; var s = 0u; for (var k = 0; k < row.Length; ++k) s = s * 3u + row[k]; return s; }
      public static int RowOfRow(int i) { var plane = Deep[i]; var row = plane[1]; return row[0] + 256 * row[1] + 65536 * plane[0][1]; }
      public static uint Each(int i) { var s = (uint)i; foreach (var x in Words[1]) s = s * 5u + x; return s; }
      public static uint EachRow(int i) { var s = 0u; foreach (var row in Words) s = s * 5u + row[i]; return s; }
      public static uint Copied(int i) { var d = new uint[3]; Array.Copy(Words[i], 1, d, 0, 2); return d[0] ^ (d[1] * 3u); }
      public static uint Whole(int i) { var d = new ReadOnlySpan<uint>(Words[i]).ToArray(); d[0] = 1u; return d[0] + d[2] + Words[i][0]; }
      public static uint WholeOfVariable(int i) { var row = Words[i]; var d = new ReadOnlySpan<uint>(row).ToArray(); d[0] = 1u; return d[0] + d[1] + row[0]; }
      public static uint View(int i) { ReadOnlySpan<uint> v = Words[1]; return v[i] + (uint)v.Length; }
      public static int Variable(int i) { int[][] t = { new[] { 1, 2 }, new[] { 3, 4 }, new[] { 5, 6 } }; return t[i][1] * 10 + t[i][0]; }
      public static uint All(int i) { var s = (uint)i; for (var k = 0; k < 2; ++k) for (var j = 0; j < 3; ++j) s = s * 31u + Words[k][j]; return s; }
    }
    """;

  private const string RowsChanged = """
    using System;
    public static class Turned {
      private static int[][] _global = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } };
      private static readonly int[][] Uneven = { new[] { 1, 2 }, new[] { 3 } };
      private static readonly string[][] Names = { new[] { "a", "bc" }, new[] { "def", "" } };
      private static int Take(int[] a, int i) => ++a[i];
      private static void Turn(ref int x) => x = -x;
      private static int[] Give() { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; return t[1]; }
      private static Func<int, int> Make(int more) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; return x => t[1][x] + more; }
      public static int Global(int i) { _global[i][0] += 5; return _global[i][0]; }
      public static int Rows(int i) => Uneven[i][0] + 10 * Uneven[i].Length;
      public static int Text(int i) => Names[i][0].Length;
      public static int Stored(int i) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; t[1][1] = 7; return t[1][i]; }
      public static int Stepped(int i) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; var a = t[1][1]++; return t[1][i] + a; }
      public static int ByReference(int i) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; Turn(ref t[1][0]); return t[1][i]; }
      public static int Replaced(int i) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; t[0] = new[] { 7, 8, 9 }; return t[0][i]; }
      public static int Through(int i) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; var r = t[1]; r[0] = 9; return t[1][i]; }
      public static int Another(int i) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; var r = t[1]; if (i > 0) r = t[0]; r[2] = 9; return r[i]; }
      public static int Passed(int i) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; return Take(t[1], i); }
      public static int Returned(int i) => Give()[i];
      public static int Captured(int i) => Make(i)(i);
      public static int Mixed(int i) { int[][] t = { new[] { 1, i, 3 }, new[] { 4, 5, 6 } }; return t[0][i]; }
      public static int Made(int i) { int[][] t = { new[] { 1, 2, 3 }, new int[3] }; return t[1][i] + t[0][i]; }
    }
    """;

  /// <summary>Test design 1, 2, 4, 5 and 6: every element type, every kind of read, every index around the bounds.</summary>
  [Test, Category("Slow")]
  public void ATableThatIsOnlyRead_IsAConstantWithTheValuesOfTheInterpreter([Values] CppStandard standard) {
    var source = Check(OnlyRead, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("\nconstexpr std::array<std::uint32_t, 4> ply_c_consts = {7u, 11u, 13u, 4294967295u};\n"));
      Assert.That(source, Does.Contain("constexpr std::array<Kind, 3> ply_c_kinds = {Kind::Low, Kind::High, static_cast<Kind>(5)};\n"));
      Assert.That(source, Does.Contain("constexpr std::array<std::int64_t, 0> ply_c_empty = {};\n"));
      Assert.That(source, Does.Match(@"constexpr std::array<std::uint32_t, 3> ply_\w_viewed = \{7u, 11u, 13u\};\n"));
      Assert.That(source, Does.Contain("  static constexpr std::array<std::int32_t, 3> t = {1, 2, (-2147483647 - 1)};\n"));
      Assert.That(Lists(source), Is.Empty);
    });
  }

  /// <summary>Test design 3 and 7: any other use, and elements that are no constant numbers.</summary>
  [Test, Category("Slow")]
  public void ATableWithAnotherUse_StaysAnArrayOfItsOwn([Values] CppStandard standard) {
    var source = Check(Changed, standard);
    Assert.That(source, Does.Not.Contain("constexpr std::array"));
    Assert.That(Lists(source), Is.Not.Empty);
  }

  /// <summary>Rows of one length (#4532), test design 1, 2, 4 and 5: every depth and every kind of read, every index around the bounds.</summary>
  [Test, Category("Slow")]
  public void ATableOfRowsThatIsOnlyRead_IsOneConstantWithTheValuesOfTheInterpreter([Values] CppStandard standard) {
    var source = Check(RowsOnlyRead, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Match(@"\nconstexpr std::array<std::array<std::uint32_t, 3>, 2> ply_\w_words = \{\{\{7u, 11u, 4294967295u\}, \{17u, 19u, 23u\}\}\};\n"));
      Assert.That(source, Does.Match(@"\nconstexpr std::array<std::array<std::array<std::uint8_t, 2>, 2>, 3> ply_\w_deep = \{\{\{\{\{1u?, 2u?\}, \{3u?, 4u?\}\}\}, "));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<Kind, 2>, 1> "));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::int64_t, 0>, 2> "));
      Assert.That(source, Does.Contain("  static constexpr std::array<std::array<std::uint8_t, 2>, 3> t = {{{1u, 2u}, {3u, 4u}, {5u, 6u}}};\n"));
      Assert.That(source, Does.Contain("const auto& row = ").And.Contain("const auto& plane = "));
      Assert.That(source, Does.Match(@"ply_\w_words\[k\]\[j\]"), "indices the loops show to be inside have no test");
      Assert.That(source, Does.Not.Contain("std::vector<std::vector<"));
    });
  }

  /// <summary>Rows of one length (#4532), test design 3 and 6: any other use of the table, of a row or of a variable that is one.</summary>
  [Test, Category("Slow")]
  public void ATableOfRowsWithAnotherUse_StaysAnArrayOfArrays([Values] CppStandard standard)
    => Assert.That(Check(RowsChanged, standard), Does.Not.Contain("constexpr std::array<std::array"));

  /// <summary>Tables of rows of one name in blocks beside each other have the length both have.</summary>
  [Test]
  public void TablesOfRowsOfOneName_CountTheShortest() {
    var source = Source(ImportCSharp("""
      public static class Arms {
        public static int Read(int i) {
          if (i > 0) { int[][] t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; return t[1][2] + t[i][0]; }
          else { int[][] t = { new[] { 1, 2 }, new[] { 4, 5 }, new[] { 7, 8 } }; return t[1][1] + t[-i][0]; }
        }
      }
      """), CppProfile.Cpp20);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint8_t, 3>, 2> t_2 = ").And.Contain("constexpr std::array<std::array<std::uint8_t, 2>, 3> t_2 = "));
      Assert.That(source, Does.Contain("ply_at(t_2[1], 2)").And.Contain("t_2[1][1]"));
    });
  }

  /// <summary>Test design 8: the variables of two functions have nothing to do with each other.</summary>
  [Test]
  public void VariablesOfOneName_AreDecidedInEachFunction() {
    var source = Source(ImportCSharp("""
      public static class Pair {
        public static int Read(int i) { int[] t = { 1, 2, 3 }; return t[i]; }
        public static int Write(int i) { int[] t = { 1, 2, 3 }; t[0] = i; return t[i]; }
      }
      """), CppProfile.Cpp20);
    Assert.That(Regex.Count(source, "constexpr std::array<std::uint8_t, 3> t = "), Is.EqualTo(1));
    Assert.That(Regex.Count(source, "^  std::array<std::int32_t, 3> t = ", RegexOptions.Multiline), Is.EqualTo(1));
  }

  /// <summary>One of two variables of a name in blocks beside each other has an element that is no constant (#4395).</summary>
  [Test]
  public void VariablesOfOneName_AreTablesWhereEachIsOne() {
    static string Of(string second) => Source(ImportCSharp($$"""
      public static class Arms {
        public static int Read(int i) {
          if (i > 0) { int[] t = { 1, 2, 3 }; return t[i]; }
          else { int[] t = { 4, {{second}}, 6 }; return t[-i]; }
        }
      }
      """), CppProfile.Cpp20);
    Assert.Multiple(() => {
      Assert.That(Regex.Count(Of("5"), "constexpr std::array<std::uint8_t, 3> t"), Is.EqualTo(2));
      Assert.That(Regex.Count(Of("i"), "constexpr std::array<std::uint8_t, 3> t"), Is.Zero);
    });
  }

  /// <summary>Test design 1 and 3: a global of the module, which no source above makes, by its uses.</summary>
  [TestCase("read", true)]
  [TestCase("length", true)]
  [TestCase("copied", true)]
  [TestCase("stored", false)]
  [TestCase("stepped", false)]
  [TestCase("given", true)]
  [TestCase("unused", false)]
  [TestCase("initializer", false)]
  [TestCase("computed", false)]
  [Category("Slow")]
  public void AGlobal_IsATableWhereItIsOnlyRead(string use, bool isTable) {
    var array = IrType.Array(IrType.U32);
    var table = new IrGlobal("table", array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [U(3), use == "computed" ? new IrUnary(IrUnaryOp.BitNot, U(5)) : U(5)]));
    var element = new IrArrayLoad(new IrGlobalRef(table), I(1));
    var second = new IrGlobal("second", array, new IrGlobalRef(table));
    var number = new IrGlobal("number", IrType.U32, U(1));
    var other = L("other", array);
    IrStmt[] body = use switch {
      "read" or "computed" => [new IrReturn(element)],
      "length" => [new IrReturn(new IrConvert(IrType.U32, new IrArrayLength(new IrGlobalRef(table))))],
      "copied" => [
        new IrDeclare(other, new IrNewArray(array, I(3))),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [new IrGlobalRef(table), I(0), R(other), I(1), I(2)])),
        new IrReturn(new IrArrayLoad(R(other), I(2)))
      ],
      "stored" => [new IrStore(new IrGlobalRef(table), I(1), U(9)), new IrReturn(element)],
      "stepped" => [new IrReturn(new IrStep(element, true, false, false))],
      "given" => [new IrDeclare(other, new IrGlobalRef(table)), new IrReturn(new IrArrayLoad(R(other), I(1)))],
      "initializer" => [new IrReturn(new IrArrayLoad(new IrGlobalRef(second), I(1)))],
      _ => [new IrReturn(new IrGlobalRef(number))]
    };
    var module = new IrModule("Globals", [Function("f", IrType.U32, [], body)]) { Globals = use switch { "initializer" => [table, second], "unused" => [table, number], _ => [table] } };

    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains("constexpr std::array<std::uint32_t, 2> ply_g_table = {3u, 5u};", StringComparison.Ordinal), Is.EqualTo(isTable), source);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"globals.hpp\"\n#include <iostream>\nint main() { std::cout << globals::f(); }\n"),
      Is.EqualTo(Convert.ToString(Eval(module, "f"), CultureInfo.InvariantCulture)));
  }

  /// <summary>Rows of one length (#4532) in a list, as JavaScript has them, test design 2, 3, 5 and 6: by their uses and by what they are made of.</summary>
  [TestCase("element", true)]
  [TestCase("count", true)]
  [TestCase("length of a row", true)]
  [TestCase("variable", true)]
  [TestCase("numbers", true)]
  [TestCase("list of lists", true)]
  [TestCase("stored", false)]
  [TestCase("stepped", false)]
  [TestCase("replaced", false)]
  [TestCase("added", false)]
  [TestCase("written through", false)]
  [TestCase("uneven", false)]
  [TestCase("computed", false)]
  [TestCase("no rows", false)]
  [TestCase("new row", false)]
  [Category("Slow")]
  public void AListOfRows_IsATableWhereItIsOnlyRead(string use, bool isTable) {
    var array = IrType.Array(IrType.I32);
    IrExpr Row(params IrExpr[] elements) => new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, elements);
    IrExpr List(IrType element, params IrExpr[] rows) => new IrCollection(IrCollectionOp.ListOf, IrType.List(element), rows);
    var initializer = use switch {
      "numbers" => List(IrType.I32, I(3), I(5)),
      "list of lists" => List(IrType.List(IrType.I32), List(IrType.I32, I(1), I(2)), List(IrType.I32, I(3), I(4))),
      "uneven" => List(array, Row(I(1), I(2)), Row(I(3), I(4), I(5))),
      "computed" => List(array, Row(I(1), I(2)), Row(I(3), new IrUnary(IrUnaryOp.BitNot, I(4)))),
      "no rows" => List(array),
      "new row" => List(array, Row(I(1), I(2)), new IrNewArray(array, I(2))),
      _ => List(array, Row(I(1), I(2)), Row(I(3), I(4)))
    };
    var table = new IrGlobal("table", initializer.Type, initializer);
    var list = new IrGlobalRef(table);
    IrExpr Get(IrExpr from, int at) => new IrCollection(IrCollectionOp.ListGet, from.Type.Element!, [from, I(at)]);
    var count = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [list]);
    var row = L("row", array);
    IrStmt[] body = use switch {
      "count" or "no rows" => [new IrReturn(count)],
      "length of a row" => [new IrReturn(new IrArrayLength(Get(list, 1)))],
      "variable" => [new IrDeclare(row, Get(list, 1)), new IrReturn(new IrArrayLoad(R(row), I(0)))],
      "numbers" => [new IrReturn(Get(list, 1))],
      "list of lists" => [new IrReturn(Get(Get(list, 1), 0))],
      "stored" => [new IrStore(Get(list, 1), I(0), I(9)), new IrReturn(new IrArrayLoad(Get(list, 1), I(0)))],
      "stepped" => [new IrReturn(new IrStep(new IrArrayLoad(Get(list, 1), I(0)), true, false, false))],
      "replaced" => [new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [list, I(1), Row(I(8), I(9))])), new IrReturn(new IrArrayLoad(Get(list, 1), I(0)))],
      "added" => [new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [list, Row(I(8), I(9))])), new IrReturn(count)],
      "written through" => [new IrDeclare(row, Get(list, 1)), new IrStore(R(row), I(0), I(9)), new IrReturn(new IrArrayLoad(Get(list, 1), I(0)))],
      _ => [new IrReturn(new IrArrayLoad(Get(list, 1), I(0)))]
    };
    var module = new IrModule("Lists", [Function("f", IrType.I32, [], body)]) { Globals = [table] };

    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains("\nconstexpr std::array<", StringComparison.Ordinal), Is.EqualTo(isTable), source);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"lists.hpp\"\n#include <iostream>\nint main() { std::cout << lists::f(); }\n"),
      Is.EqualTo(Convert.ToString(Eval(module, "f"), CultureInfo.InvariantCulture)));
  }

  /// <summary>Test design 1: truth values, of which no frontend of the tests makes a table.</summary>
  [Test, Category("Slow")]
  public void ATableOfTruthValues_IsAConstant([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var flags = new IrModuleConst("flags", IrType.Array(IrType.Bool), [1, 0, 1]);
    var i = L("i", IrType.I32);
    var module = new IrModule("Flags", [Function("f", IrType.Bool, [i], new IrReturn(new IrArrayLoad(new IrConstRef(flags), R(i))))]) { Constants = [flags] };

    Assert.That(Source(module, profile), Does.Contain("constexpr std::array<bool, 3> ply_c_flags = {true, false, true};\n"));
    Assert.That(CompileAndRun(module, profile, "#include \"flags.hpp\"\n#include <iostream>\nint main() { std::cout << flags::f(0) << flags::f(1) << flags::f(2); }\n"), Is.EqualTo("101"));
  }

  /// <summary>A static field is declared in the header and stays what it is, for a copy from it too.</summary>
  [Test, Category("Slow")]
  public void AStaticFieldOfAClass_StaysAnArray([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var array = IrType.Array(IrType.I32);
    var table = new IrGlobal("Table", array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [I(4), I(5)]));
    var box = new IrClassType("Box");
    box.Define([]);
    box.DefineMembers([], [], [], [table]);
    var other = L("other", array);
    var module = new IrModule("Statics", [Function("f", IrType.I32, [],
      new IrDeclare(other, new IrNewArray(array, I(2))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [new IrGlobalRef(table), I(0), R(other), I(0), I(2)])),
      new IrReturn(new IrArrayLoad(R(other), I(1))))]) { Globals = [table], Types = [box] };

    Assert.That(Source(module, profile), Does.Not.Contain("constexpr std::array").And.Contain("ply_array_copy(Box::"));
    Assert.That(CompileAndRun(module, profile, "#include \"statics.hpp\"\n#include <iostream>\nint main() { std::cout << statics::f(); }\n"), Is.EqualTo("5"));
  }

  /// <summary>The arrays of numbers the C++ makes of a list of constants when it runs.</summary>
  private static List<string> Lists(string source) => [.. Regex.Matches(source, @"std::vector<[^>]*>( \w+ = )?\{-?\d[^}]*\}").Select(match => match.Value)];

  private static string Source(IrModule module, CppProfile profile) => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>Calls every public function of a source with the indices around the bounds of its tables, and gives the C++.</summary>
  private static string Check(string text, CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(text), profile);
    var name = Regex.Match(text, @"static class (\w+)").Groups[1].Value.ToLowerInvariant();
    var calls = new StringBuilder();
    var expected = new List<string>();
    foreach (var function in module.Functions.Where(function => function.IsPublic))
      for (var index = -1; index <= 6; ++index) {
        calls.Append(CultureInfo.InvariantCulture, $"  show([] {{ return {name}::{Regex.Replace(function.Name, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant()}({index}); }});\n");
        expected.Add($"{Value(module, function.Name, index)}");
      }

    var output = CompileAndRun(module, profile, $$"""
      #include "{{name}}.hpp"
      #include <iostream>
      #include <stdexcept>

      template <typename F>
      void show(F call) {
        try {
          std::cout << +call() << '\n';
        } catch (const std::out_of_range&) {
          std::cout << "out of range\n";
        }
      }

      int main() {
      {{calls}}}
      """, flags: ["-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
    return Source(module, profile);
  }

  private static string Value(IrModule module, string function, int index) {
    try {
      return Convert.ToString(Eval(module, function, index), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException) {
      return "out of range";
    }
  }

}
