using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Arrays of small arrays in C++ (#4055): in the frame of a function a <c>std::array</c> of <c>std::array</c>, and a row
/// that is taken out of its container for good has one name. All give the values of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppRowTests {

  /// <summary>Test design 1, 2, 3, 8 and 9: every array of these functions is one of a frame.</summary>
  private const string InFrame = """
    using System;
    public static class Rows {
      private static uint[][] Turn(uint[] a, uint[] b) { return new[] { new[] { a[1], b[0] ^ 5u }, new[] { b[1] + 1u, a[0] } }; }
      public static uint Scenario(int i) { uint[] x = { (uint)i, 2u }, y = { 3u, 4u }; for (var k = 0; k < 3; ++k) { var r = Turn(x, y); x = r[0]; y = r[1]; x[0] += 1u; } return x[0] * 1000u + x[1] * 100u + y[0] * 10u + y[1]; }
      private static int[][] Three(int i) => new[] { new[] { i, 2 }, new[] { 3, i + 4 }, new[] { 5, 6 } };
      public static int InPlace(int i) { var r = Three(i); r[1][0] = r[1][0] + 7; r[2][1] = r[0][1] - 1; return r[0][0] + r[1][0] * 10 + r[2][1] * 100 + r.Length + r[1].Length; }
      public static int ByIndex(int i) { var r = Three(1); return r[i][1]; }
      public static int ElementByIndex(int i) { var r = Three(1); return r[1][i]; }
      public static int Above(int i) { var r = Three(i); return r[3][0]; }
      public static int ElementAbove(int i) { var r = Three(i); return r[0][2]; }
      public static int OfCall(int i) => Three(i)[1][1] * 10 + Three(i)[i][0];
      private static long[][] Pairs(int i) => new[] { new long[] { i, 1 }, new long[] { 2, i } };
      public static long Walked(int i) { var sum = 0L; foreach (var row in Pairs(i)) foreach (var x in row) sum = sum * 10 + x; return sum; }
      public static long RowWalked(int i) { var sum = 0L; foreach (var x in Pairs(i)[1]) sum = sum * 10 + x; var r = Pairs(i); foreach (var x in r[0]) sum = sum * 10 + x; return sum; }
      private static int Sum(byte[] a) => a[0] * 10 + a[1];
      private static void Raise(byte[] a) { a[0]++; }
      public static int Passed(int i) { var r = new[] { new byte[] { (byte)i, 2 }, new byte[] { 3, 4 } }; Raise(r[1]); Raise(r[0]); return Sum(r[0]) * 100 + Sum(r[1]); }
      private static void Mix(ulong[][] r, ulong k) { r[0][1] = r[0][1] + k; r[1][0] = r[1][0] ^ r[0][1]; }
      private static ulong Both(ulong[][] r) => r[0][1] * 100 + r[1][0];
      public static ulong Containers(int i) { var r = new[] { new ulong[] { 1, (ulong)i }, new ulong[] { 3, 4 } }; Mix(r, 5); Mix(r, 6); return Both(r); }
      private static short[][] Next(short[][] r) => new[] { new short[] { (short)(r[1][0] + 1), r[0][1] }, new short[] { r[0][0], (short)(r[1][1] * 2) } };
      public static int Replaced(int i) { var r = new[] { new short[] { (short)i, 2 }, new short[] { 3, 4 } }; for (var k = 0; k < 3; ++k) r = Next(r); return r[0][0] * 1000 + r[0][1] * 100 + r[1][0] * 10 + r[1][1]; }
      private static double[][] Chosen(int i) => i > 2 ? new[] { new double[] { i, 1 }, new double[2] } : new[] { new double[] { 0.5, i }, new double[] { 7, 8 } };
      public static double Choice(int i) { var r = Chosen(i); return r[0][0] * 10 + r[0][1] + r[1][1]; }
      private static float[] First(int i) { var r = new[] { new float[] { i, 1 }, new float[] { 2, 3 } }; r[0][1] = 4; return r[0]; }
      public static float Given(int i) { var a = First(i); a[0]++; return a[0] * 10 + a[1]; }
      public static int InBranch(int i) { var r = new[] { new sbyte[] { (sbyte)i, 1 }, new sbyte[] { 2, 3 } }; sbyte[] a = { 7, 8 }; if (i > 2) { a = r[1]; a[0]++; } else { { a = r[0]; } a[1]--; } return a[0] * 10 + a[1]; }
      public static int Deep(int i) { var r = new[] { new[] { new ushort[] { 1, (ushort)i } }, new[] { new ushort[] { 3, 4 } } }; var a = r[0]; a[0][1] = 2; return a[0][1] * 10 + a[0][0] + r[1][0][0]; }
      public static int One(int i) { var r = new[] { new char[] { (char)i } }; r[0][0] = 'x'; return r[0][0] + i; }
      public static int Blocks(int i) { var sum = 0; { var r = Three(i); var a = r[0]; a[0]++; sum += a[0]; } { var r = Three(i + 1); var a = r[0]; a[0]--; sum += a[0] * 100; } return sum; }
    }
    """;

  /// <summary>Test design 4 and 5: no array of these functions is one of a frame, and two names of a row show the same.</summary>
  private const string OnHeap = """
    using System;
    using System.Collections.Generic;
    public enum Kind { None, Low = 3, High = 9 }
    public sealed class Keeper { public int[][] Rows; public Keeper(int i) { Rows = new[] { new[] { i, 2 }, new[] { 3, 4 } }; } public int[][] Give() => Rows; }
    public static class Heap {
      public static uint Twice(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var x = r[0]; x[0] += 40u; return r[0][0]; }
      public static int InLoop(int i) { var r = new[] { new[] { i, 2 }, new[] { 3, 4 } }; var sum = 0; for (var k = 0; k < 3; ++k) { var x = r[0]; x[0]++; sum = sum * 10 + x[0]; } return sum; }
      public static byte ByIndex(int i) { var r = new[] { new byte[] { 1, 2 }, new byte[] { 3, 4 } }; var x = r[0]; x[1] = 9; return r[i][1]; }
      public static long SecondName(int i) { var r = new[] { new long[] { i, 2 }, new long[] { 3, 4 } }; var s = r; var x = r[0]; x[0] += 5; return s[0][0]; }
      private static ulong Take(ulong[][] r) { var x = r[0]; x[0] += 5; return x[0]; }
      public static ulong FromParameter(int i) { var r = new[] { new ulong[] { (ulong)i, 2 }, new ulong[] { 3, 4 } }; return Take(r) * 100 + r[0][0]; }
      public static int FromField(int i) { var k = new Keeper(i); var r = k.Give(); var x = r[0]; x[0] += 5; return k.Rows[0][0]; }
      public static short Captured(int i) { var r = new[] { new short[] { (short)i, 2 }, new short[] { 3, 4 } }; Func<short> f = () => r[0][0]; var x = r[0]; x[0] += 5; return f(); }
      public static float SameRow(int i) { var a = new float[] { i, 2 }; var r = new[] { a, a }; var x = r[0]; x[0] += 5; return r[1][0]; }
      public static int Compound(int i) { var r = new[] { new Kind[] { Kind.Low, Kind.None } }; r[0][0] |= Kind.High; return (int)r[0][0] + i; }
      public static int Before(int i) { var r = new[] { new Kind[] { Kind.Low, Kind.None }, new Kind[] { Kind.None, Kind.None } }; var x = r[0]; var y = r[0]; y[0] = Kind.High; return (int)x[0] + i; }
      private static double[][] Lengths(int i) => new[] { new double[] { i, 2 }, new double[] { 3 } };
      public static double TwoLengths(int i) { var r = Lengths(i); return r[0][1] * 10 + r[1][0] + r[0][0]; }
      public static int Stored(int i) { var r = new[] { new sbyte[] { (sbyte)i, 2 }, new sbyte[] { 3, 4 } }; r[1] = new sbyte[] { 7, 8 }; return r[1][0] * 10 + r[0][0]; }
      public static int Unset(int i) { var r = new ushort[2][]; r[0] = new ushort[] { (ushort)i, 2 }; r[1] = new ushort[] { 3, 4 }; return r[i][0]; }
      public static int Grown(int i) { var r = new List<char[]> { new char[] { (char)i, 'b' } }; r.Add(new char[] { 'c', 'd' }); return r[1][0] + r[0][0]; }
    }
    """;

  /// <summary>Test design 6: rows whose length nobody knows are moved out of their container, and so are those a view goes on with.</summary>
  private const string Moved = """
    using System;
    public static class Moves {
      public static long Viewed(int i) { var r = new[] { new long[] { i, 2 }, new long[] { 3, 4 } }; Span<long> v = r[0]; var x = r[0]; v[0] += 33; return x[0]; }
      public static int ViewedAndAssigned(int i) { var r = new[] { new[] { i, 2 }, new[] { 3, 4 } }; int[] x = { 5, 6 }; var v = r[1].AsSpan(); x[0]++; x = r[1]; v[0] += 33; return x[0]; }
      private static uint[][] Split(int n) { var r = new[] { new uint[n + 1], new uint[n + 2] }; r[0][0] = 5; r[1][1] = 6; return r; }
      private static uint[] First(int n) { var r = Split(n); return r[0]; }
      public static uint F(int i) { var r = Split(i); var a = r[0]; var b = r[1]; a[0] += 2; b[0]++; b = First(i); return a[0] * 100 + b[0] * 10 + (uint)a.Length; }
    }
    """;

  /// <summary>Test design 7: a function others may call, as the one of KNOT is.</summary>
  private const string Copied = """
    public static class Copy {
      public static uint[][] Turn(uint[] a, uint[] b) { return new[] { new[] { a[1], b[0] ^ 5u }, new[] { b[1] + 1u, a[0] } }; }
      public static uint F(int i) { uint[] x = { (uint)i, 2u }, y = { 3u, 4u }; for (var k = 0; k < 3; ++k) { var r = Turn(x, y); x = r[0]; y = r[1]; x[0] += 1u; } return x[0] * 1000u + x[1] * 100u + y[0] * 10u + y[1]; }
    }
    """;

  private static string BehindTheHelpers(string source) => source[source.IndexOf("\n} // namespace\n", StringComparison.Ordinal)..];

  [Test, Category("Slow")]
  public void RowsOfOneLength_AreInTheFrame([Values] CppStandard standard) {
    var source = Check(InFrame, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("static std::array<std::array<std::uint32_t, 2>, 2> turn(const std::array<std::uint32_t, 2>& a, const std::array<std::uint32_t, 2>& b)"));
      Assert.That(source, Does.Contain("x = r[0];").And.Contain("r[1][0]").And.Contain("std::array<std::array<std::array<std::uint16_t, 2>, 1>, 2> r"));
      Assert.That(source, Does.Contain("ply_at(r, 3)").And.Contain("ply_at(r[0], 2)"), "an index outside keeps its test");
      Assert.That(BehindTheHelpers(source), Does.Not.Contain("std::vector<").And.Not.Contain("std::shared_ptr<std::").And.Not.Contain("std::move("));
    });
  }

  [Test, Category("Slow")]
  public void RowsWithAnotherNameOrUse_StayOnTheHeap([Values] CppStandard standard) {
    var source = Check(OnHeap, standard);
    Assert.That(source, Does.Not.Contain("std::array<"));
  }

  [Test, Category("Slow")]
  public void ATakenRowOnTheHeap_IsMoved([Values] CppStandard standard) {
    var source = Check(Moved, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("a = std::move(ply_at(r, 0));").And.Contain("b = std::move(ply_at(r, 1));").And.Contain("return std::move(ply_at(r, 0));"));
      Assert.That(BehindTheHelpers(source), Does.Not.Contain("std::shared_ptr<").And.Not.Contain("std::array<"));
    });
  }

  [Test, Category("Slow")]
  public void AFunctionOthersMayCall_HasACopyThatGivesRowsOfTheFrame([Values] CppStandard standard) {
    var source = Check(Copied, standard);
    Assert.That(source, Does.Contain("static std::array<std::array<std::uint32_t, 2>, 2> turn_frames(").And.Contain("r = turn_frames(x, y);"));
  }

  /// <summary>Test design 8: the rows of a container take its room together.</summary>
  [TestCase(512, true)]
  [TestCase(513, false)]
  public void TheRowsOfAContainer_TakeAtMostOnePage(int length, bool isInFrame) {
    var source = Source(ImportCSharp($$"""
      public static class Rooms {
        public static int F(int i) { var r = new[] { new int[{{length}}], new int[{{length}}] }; r[1][1] = i; return r[1][1] + r[0][0]; }
      }
      """), CppProfile.Cpp20);
    Assert.That(Regex.Count(source, $@"std::array<std::array<std::int32_t, {length}>, 2> r\b"), Is.EqualTo(isInFrame ? 1 : 0), source);
  }

  /// <summary>Test design 4: lists, as JavaScript's array literals are, and what no C# of the tests writes.</summary>
  [TestCase("taken", true)]
  [TestCase("assigned", false)]
  [TestCase("bound", false)]
  [TestCase("read before", true)]
  [TestCase("read behind", false)]
  [TestCase("one node", false)]
  public void ARowOfAList_IsTakenWhereItsContainerStays(string use, bool isTaken) {
    var (row, rows) = (IrType.List(IrType.I32), IrType.List(IrType.List(IrType.I32)));
    var (n, r, a) = (L("n", IrType.I32), L("r", rows), L("a", row));
    IrExpr Made() => new IrCollection(IrCollectionOp.ListOf, rows, [new IrCollection(IrCollectionOp.ListOf, row, [R(n), I(5)])]);
    IrStmt[] rest = use switch {
      "assigned" => [new IrAssign(r, Made())],
      "bound" => [new IrExprStmt(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrBind(r, Made())]))],
      _ => []
    };
    var load = new IrCollection(IrCollectionOp.ListGet, row, [R(r), I(0)]);
    var other = new IrExprStmt(use == "one node" ? load : new IrCollection(IrCollectionOp.ListGet, row, [R(r), I(0)]));
    IrStmt[] before = use is "read before" or "one node" ? [other] : [];
    if (use == "read behind")
      rest = [other];
    var body = Block([new IrDeclare(r, Made()), .. before, new IrDeclare(a, load), .. rest, new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(a), I(1)]))]);
    Assert.That(CppTakenRows.Of(body, new HashSet<IrLocal>()), isTaken ? Is.EqualTo(new[] { ((IrExpr)load, r) }) : Is.Empty);
  }

  /// <summary>Test design 2: a loop over the rows of a list, as JavaScript's <c>for</c> … <c>of</c> is, whose variable takes room beside them.</summary>
  [TestCase(341, true)]
  [TestCase(342, false)]
  [Category("Slow")]
  public void TheRowsOfAList_AreWalkedOver(int length, bool isInFrame) {
    var (row, rows) = (IrType.List(IrType.I32), IrType.List(IrType.List(IrType.I32)));
    var (n, r, a, x) = (L("n", IrType.I32), L("r", rows), L("a", row), L("x", IrType.I32));
    IrExpr Row(int first) => new IrCollection(IrCollectionOp.ListOf, row, [R(n), .. Enumerable.Range(first, length - 1).Select(value => I(value))]);
    var sum = new IrAssign(n, Bin(IrBinaryOp.Add, R(n), R(x)));
    var module = new IrModule("Walks", [Function("f", IrType.I32, [n], [
      new IrDeclare(r, new IrCollection(IrCollectionOp.ListOf, rows, [Row(1), Row(5)])),
      new IrForEachCollection(R(r), EnumerationMode.Live, a, null, Block(new IrForEachCollection(R(a), EnumerationMode.Live, x, null, Block(sum)))),
      new IrReturn(R(n))
    ]) with { IsPublic = true }]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains($"std::array<std::array<std::int32_t, {length}>, 2> r", StringComparison.Ordinal), Is.EqualTo(isInFrame), source);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"walks.hpp\"\n#include <iostream>\nint main() { std::cout << walks::f(9); }\n"),
      Is.EqualTo(Convert.ToString(Eval(module, "f", 9), CultureInfo.InvariantCulture)));
  }

}
