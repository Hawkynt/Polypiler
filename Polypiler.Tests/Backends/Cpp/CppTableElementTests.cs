using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The tables of <c>int</c> with the narrowest type that holds their numbers (#4832). The oracle is the interpreter of the IR
/// beside the program g++ compiles with every warning an error, each index around the bounds.
/// </summary>
[TestFixture]
public sealed class CppTableElementTests {

  /// <summary>Test design 1, 3 and 6: each kind of table and each place an element may stand in.</summary>
  [Test, Category("Slow")]
  public void ATableOfInt_HasTheNarrowestType([Values] CppStandard standard) {
    var source = Check("""
      public static class Narrow {
        private static readonly int[] Box = { 7, 200, 255 }, Below = { -1, 5, -128 }, Wide = { 0, 65535, 256 }, Deep = { -32768, 32767, 300 };
        private static readonly int[][] Rows = { new[] { 1, 2, 3 }, new[] { 4, 5, 250 } };
        private sealed class Cell { public int Value; public Cell(int value) { this.Value = value; } }
        private static int Twice(int x) => x * 2;
        public static int Sum(int i) => Box[i] * 1000 + (Below[i] ^ Wide[i]) - ~Deep[i];
        public static uint Shifted(int i) => ((uint)Box[i] << 24) | (uint)Below[i];
        public static int Moved(int i) => (Box[i] << 24) + (-Below[i] << 20) + (Below[i] >> 1) + (1 << (Box[i] & 31));
        public static int Divided(int i) => Wide[i] / 7 + Deep[i] % 9 + 1000 / (Box[i] - 1);
        public static long Far(int i) => (long)Deep[i] * 4000000000L + Box[i];
        public static double Half(int i) => Below[i] / 2.0 + Box[i];
        public static byte Low(int i) => (byte)Box[i];
        public static sbyte Other(int i) => (sbyte)Box[i];
        public static int Chosen(int i) => (i > 1 ? Box[i] : Below[i]) + Wide[i];
        public static int Given(int i) { var x = Box[i]; x += Below[i]; var c = new Cell(Wide[i]); c.Value -= Twice(Box[i]); return x + c.Value; }
        public static int Inner(int i) => Box[Rows[0][i] - 1] + Rows[1][i];
        public static int Row(int i) { var s = 0; for (var k = 0; k < Rows.Length; ++k) { var row = Rows[k]; s = s * 300 + row[i]; } return s; }
        public static int Named(int i) { var named = Rows; var row = named[1]; var s = named.Length; for (var k = 0; k < named.Length; ++k) s = s * 300 + named[k][i]; return s - row[i]; }
        public static int Local(int i) { int[] t = { 9, 8, 255 }; return t[i] - t.Length; }
        public static int Each(int i) { var s = i; foreach (var x in Below) s = s * 3 + x; return s; }
        public static int Stored(int i) { var a = new int[3]; a[1] = Below[i]; return a[1] - 1; }
        public static uint Turned(int i) => System.Numerics.BitOperations.RotateLeft((uint)i * 77u + 5u, Box[i]);
        public static int Counted(int i) { var listed = new System.Collections.Generic.List<int> { 3, 4, 200 }; var l = new System.Collections.Generic.List<int>(); l.Add(Box[i]); l.Add(listed[i]); l[0] = Below[i]; return l[0] * 7 + l[1] + listed.Count; }
        public static int Closed(int i) { System.Func<int, int> f = k => Box[k] - 300; return f(i) + f(0); }
        public static int Dropped(int i) { for (var k = 0; k < Rows.Length; ++k) _ = Rows[k]; _ = Box[i]; return Rows[1][i]; }
        public static int Above(int i) => (Box[i] > 0 ? 1 : 0) + (Box[i] <= 254 ? 2 : 0) + (200 == Box[i] ? 4 : 0) + (Below[i] < 0 ? 8 : 0);
      }
      """, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("constexpr std::array<std::uint8_t, 3> ply_c_box = {7u, 200u, 255u};"));
      Assert.That(source, Does.Contain("constexpr std::array<std::int8_t, 3> ply_c_below = {-1, 5, -128};"));
      Assert.That(source, Does.Contain("constexpr std::array<std::uint16_t, 3> ply_c_wide = {0u, 65535u, 256u};"));
      Assert.That(source, Does.Contain("constexpr std::array<std::int16_t, 3> ply_c_deep = {-32768, 32767, 300};"));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint8_t, 3>, 2> ply_g_rows = {{{1u, 2u, 3u}, {4u, 5u, 250u}}};"));
      Assert.That(source, Does.Contain("static constexpr std::array<std::uint8_t, 3> t = {9u, 8u, 255u};"));
      Assert.That(source, Does.Not.Contain("static_cast<std::uint8_t>("));
      Assert.That(source, Does.Contain("static_cast<std::int8_t>("));
    });
  }

  /// <summary>Test design 2: the largest and the smallest number of each type, and the next ones.</summary>
  [TestCase("0, 255", "std::uint8_t")]
  [TestCase("0, 256", "std::uint16_t")]
  [TestCase("-1, 127", "std::int8_t")]
  [TestCase("-1, 128", "std::int16_t")]
  [TestCase("-128, 0", "std::int8_t")]
  [TestCase("-129, 0", "std::int16_t")]
  [TestCase("0, 65535", "std::uint16_t")]
  [TestCase("0, 65536", "std::int32_t")]
  [TestCase("-1, 32767", "std::int16_t")]
  [TestCase("-1, 32768", "std::int32_t")]
  [TestCase("-32768, 0", "std::int16_t")]
  [TestCase("-32769, 0", "std::int32_t")]
  public void TheNumbers_DecideTheType(string numbers, string type)
    => Assert.That(Of($"static readonly int[] T = {{ {numbers} }}; public static int F(int i) => T[i] + 1;"), Does.Contain($"constexpr std::array<{type}, 2> ply_c_t = "));

  /// <summary>Test design 4: a use that takes its type from the element, or asks for the table as a whole.</summary>
  [TestCase("public static int F(int i) => System.Math.Max(T[i], 9);", TestName = "AMaximum")]
  [TestCase("public static int F(int i) => System.Math.Max(i > 1 ? T[i] : T[0], 9);", TestName = "AChoiceInAMaximum")]
  [TestCase("public static string F(int i) => T[i].ToString();", TestName = "AText")]
  [TestCase("public static int F(int i) { switch (T[i]) { case 7: return 1; case 300: return 2; default: return 3; } }", TestName = "ASwitch")]
  [TestCase("static int _n; static int Bump() => ++_n; static int Pair(int a, int b) { _n += a; return a * 3 - b; } public static int F(int i) => Pair(Bump() + System.Math.Max(T[i], 9), Bump());", TestName = "AMaximumInFrontOfACall")]
  [TestCase("public enum Kind { One = 1 } public static Kind F(int i) => (Kind)T[i];", TestName = "AnEnum")]
  [TestCase("public static int[] F(int i) { var a = new int[3]; System.Array.Copy(T, a, 2); a[2] = T[i]; return a; }", TestName = "ACopy")]
  [TestCase("private static int First(System.ReadOnlySpan<int> s) => s[0]; public static int F(int i) => First(T) + T[i];", TestName = "AView")]
  [TestCase("public static int F(int i) { var r = Rows[1]; return System.Math.Max(r[i], 2) + T[i] * 70000; } static readonly int[][] Rows = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } };", TestName = "ARowInAMaximum")]
  public void AnotherUse_KeepsTheType(string members) {
    var source = Of($"static readonly int[] T = {{ 7, 200, 255 }}; {members}");
    var isOfRows = members.Contains("Rows", StringComparison.Ordinal);
    Assert.That(source, Does.Contain(isOfRows ? "constexpr std::array<std::array<std::int32_t, 3>, 2> ply_g_rows = " : "constexpr std::array<std::int32_t, 3> ply_c_t = "));
  }

  /// <summary>A variable that is a reference to a whole table (#4780) is no use of its own: what is read through it decides.</summary>
  [TestCase("r[1][i] + r.Length", "std::uint8_t")]
  [TestCase("System.Math.Max(r[1][i], 2)", "std::int32_t")]
  public void AReferenceToATable_IsReadLikeTheTable(string value, string type) {
    var source = Of($"static readonly int[][] Rows = {{ new[] {{ 1, 2, 3 }}, new[] {{ 4, 5, 6 }} }}; public static int F(int i) {{ var r = Rows; return {value}; }}");
    Assert.That(source, Does.Contain("const auto& r = ply_g_rows;").And.Contain($"constexpr std::array<std::array<{type}, 3>, 2> ply_g_rows = "));
  }

  /// <summary>Test design 5: a comparison the type would decide keeps it.</summary>
  [TestCase("T[i] < 0", false)]
  [TestCase("T[i] >= 0", false)]
  [TestCase("T[i] > 0", true)]
  [TestCase("T[i] <= 0", true)]
  [TestCase("T[i] < 255", true)]
  [TestCase("T[i] <= 255", false)]
  [TestCase("T[i] > 255", false)]
  [TestCase("T[i] == 255", true)]
  [TestCase("T[i] != 256", false)]
  [TestCase("T[i] == -1", false)]
  [TestCase("0 > T[i]", false)]
  [TestCase("0 <= T[i]", false)]
  [TestCase("0 < T[i]", true)]
  [TestCase("255 >= T[i]", false)]
  [TestCase("T[i] < i", true)]
  public void AComparison_KeepsTheTypeWhereItWouldDecide(string condition, bool isNarrow)
    => Assert.That(Of($"static readonly int[] T = {{ 7, 200, 255 }}; public static bool F(int i) => {condition};"), Does.Contain($"constexpr std::array<std::{(isNarrow ? "uint8_t" : "int32_t")}, 3> ply_c_t = "));

  /// <summary>Test design 7: a table of another type keeps it.</summary>
  [TestCase("static readonly uint[] T = { 1u, 2u }; public static uint F(int i) => T[i] - 5u;", "std::uint32_t")]
  [TestCase("static readonly long[] T = { 1L, 2L }; public static long F(int i) => T[i] << 40;", "std::int64_t")]
  [TestCase("static readonly double[] T = { 1, 2 }; public static double F(int i) => T[i] / 2;", "double")]
  [TestCase("static readonly double[][] T = { new[] { 1.0, 2.0 }, new[] { 3.0, 4.0 } }; public static double F(int i) => T[i][1] / 2;", "std::array<double, 2>")]
  [TestCase("static readonly byte[][] T = { new byte[] { 1, 2 }, new byte[] { 3, 4 } }; public static int F(int i) => T[i][1] / 2;", "std::array<std::uint8_t, 2>")]
  [TestCase("enum Kind { One = 1, Two = 2 } static readonly Kind[] T = { Kind.One, Kind.Two }; public static int F(int i) => (int)T[i];", "Kind")]
  public void ATableOfAnotherType_KeepsIt(string members, string type) => Assert.That(Of(members), Does.Contain($"constexpr std::array<{type}, 2> ply_").And.Contain("_t = "));

  /// <summary>Two tables of one name in blocks beside each other have one type, which holds the numbers of both.</summary>
  [Test]
  public void TablesOfOneName_HaveOneType() {
    var source = Of("public static int F(int i) { if (i > 1) { int[] t = { 1, 2, 3 }; return t[i - 2] + 1; } else { int[] t = { 4, 500, 6 }; return t[i] + 2; } }");
    Assert.That(source, Does.Contain("std::array<std::uint16_t, 3> t_2 = {1u, 2u, 3u};").And.Contain("std::array<std::uint16_t, 3> t_2 = {4u, 500u, 6u};"));
  }

  /// <summary>What a closure reads is looked at like the rest of its function.</summary>
  [Test]
  public void AMaximumInAClosure_KeepsTheType()
    => Assert.That(Of("static readonly int[] T = { 7, 200, 255 }; public static int F(int i) { System.Func<int, int> f = k => System.Math.Max(T[k], 9); return f(i) + T[i]; }"), Does.Contain("constexpr std::array<std::int32_t, 3> ply_c_t = "));

  /// <summary>A rotated number is given to a function that takes its type from it; the count is an int.</summary>
  [Test]
  public void ARotatedElement_KeepsTheType()
    => Assert.That(Of("static readonly int[] T = { 7, 200, 255 }; public static int F(int i) => int.RotateLeft(T[i], 3);"), Does.Contain("constexpr std::array<std::int32_t, 3> ply_c_t = "));

  /// <summary>A member of a class that is a reference to a table of the module has the type its callers know; a table only private members name has the narrow one.</summary>
  [TestCase("public", "std::int32_t")]
  [TestCase("private", "std::uint8_t")]
  public void ATableAMemberNames_HasTheTypeOfTheMember(string visibility, string type) {
    var files = CppEmitter.Emit(ImportCSharp($"public static class Boxes {{ internal static readonly int[] T = {{ 1, 2, 3 }}; }} public sealed class C {{ {visibility} readonly int[] TABLE; public C() {{ this.TABLE = Boxes.T; }} public int F(int i) => this.TABLE[i] + 1; }}"), CppProfile.Cpp20);
    Assert.That(files.Select(file => file.Content), Has.Some.Contains($"constexpr std::array<{type}, 3> "));
  }

  /// <summary>A table the header declares is the interface of its class.</summary>
  [Test]
  public void ATableOfTheHeader_KeepsTheType()
    => Assert.That(CppEmitter.Emit(ImportCSharp("public sealed class C { public readonly int[] T = { 1, 2, 3 }; public int F(int i) => this.T[i] + 1; }"), CppProfile.Cpp20).Select(file => file.Content), Has.One.Contains("  static constexpr std::array<std::int32_t, 3> t = ").And.None.Contains("std::uint8_t"));

  private static string Of(string members) => Source(ImportCSharp($"public static class C {{ {members} }}"), CppProfile.Cpp20);

}
