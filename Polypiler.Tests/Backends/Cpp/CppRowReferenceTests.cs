using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A variable that only looks into a row is a C++ reference to it (#4075), where nothing gives the way to the row another
/// value while the variable lives. All functions give the values of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppRowReferenceTests {

  /// <summary>Test design 1, 2, 3, 6, 8, 9 and 10: every name of a row in these functions is a reference, and no row is shared.</summary>
  private const string Referred = """
    using System;
    using System.Collections.Generic;
    public enum Kind { None, Low = 3, High = 9 }
    public sealed class Holder {
      public byte[][] Rows; private short[][] _own; private int _count; private List<long[]> _list = new List<long[]>();
      public Holder(int i) { Rows = new[] { new[] { (byte)i, (byte)2 }, new byte[] { 3, 4 } }; _own = new[] { new short[] { 1, 5 }, new short[] { 6, 7 } }; _list.Add(new long[] { i, 9 }); _list.Add(new long[] { 8, 9 }); }
      private void Touch() { _own[1][0] += 9; _count++; }
      public int Own(int i) { var t = _own[1]; t[0] += (short)i; _count++; Touch(); t[1] ^= 3; return _own[1][0] * 100 + _own[1][1] + _count; }
      public long Listed(int i) { var t = _list[1]; t[0] += i; t[1]--; return _list[1][0] * 100 + _list[1][1]; }
    }
    public sealed class Outer { public Holder Inner; public Outer(int i) { Inner = new Holder(i); } }
    public static class Referred {
      private static readonly uint[][] _table = { new uint[] { 1, 2 }, new uint[] { 3, 4 } };
      private static ulong[][] New(int i) => new[] { new ulong[] { (ulong)i, 2 }, new ulong[] { 3, 4 } };
      private static ulong Mix(ulong[][] r, int i) { var t = r[1]; t[0] += (ulong)i; t[1] = t[0] ^ r[0][1]; return t[1]; }
      private static ulong Peek(ulong[][] r, int i) { var t = r[i & 1]; var u = r[0]; return t[0] * 10 + u[1]; }
      public static uint Written(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var t = r[1]; t[0] ^= 9u; t[1] += r[1][0]; r[0][0] = t[1]; return r[1][0] * 100 + r[1][1] * 10 + r[0][0]; }
      public static ulong Parameter(int i) { var r = New(i); var a = Mix(r, i); return a * 1000 + r[1][0] * 10 + r[1][1] + Peek(r, i); }
      public static uint Global(int i) { var t = _table[1]; t[0] += (uint)i; var a = _table[1][0]; t[0] -= (uint)i; return a * 100 + t[0]; }
      public static int Field(int i) => new Holder(i).Own(i);
      public static long ListOfField(int i) => new Holder(i).Listed(i);
      public static int FieldOfField(int i) { var o = new Outer(i); var t = o.Inner.Rows[1]; t[0] += 5; return t[0] * 100 + o.Inner.Rows[1][0]; }
      public static double Deep(int i) { var c = new[] { new[] { new double[] { i, 1 }, new double[] { 2, 3 } }, new[] { new double[] { 4, 5 }, new double[] { 6, 7 } } }; var m = c[1]; var t = m[0]; t[0] += 5; m[0][1] *= 7; return c[1][0][0] * 100 + c[1][0][1] + t[1]; }
      public static int Looks(int i) { var r = new[] { new sbyte[] { (sbyte)i, 2 }, new sbyte[] { 3, 4 } }; var t = r[1]; var s = 0; foreach (var x in t) { s = s * 10 + x; t[1] = 7; } t[0]++; return s * 10 + t.Length + r[1][0]; }
      public static int Copies(int i) { var r = new[] { new char[2], new char[2] }; r[0][1] = (char)i; var t = r[1]; Array.Copy(r[0], 0, t, 0, 2); Array.Fill(r[0], 'c'); t[0]++; return r[1][0] * 100 + r[1][1] * 10 + r[0][1]; }
      public static float InFront(int i) { var r = new[] { new float[] { i, 2 }, new float[] { 3, 4 } }; var s = 0f; for (var k = 0; k < 2; ++k) { r = new[] { new float[] { k, 2 }, new float[] { s, 4 } }; { var t = r[1]; t[0] += 5; s += t[0]; } r = new[] { new float[] { s, 2 }, new float[] { 3, 4 } }; } return s * 10 + r[0][0]; }
      public static int Compound(int i) { var r = new[] { new Kind[] { Kind.Low, Kind.None } }; r[0][0] |= Kind.High; return (int)r[0][0] + i; }
      public static long Viewed(int i) { var r = new[] { new long[] { i, 2 }, new long[] { 3, 4 } }; Span<long> v = r[0]; var t = r[0]; v[0] += 33; return t[0]; }
      public static int OnlyRead(int i) { var r = new[] { new[] { i, 2 }, new[] { 3, 4 } }; var u = r[1]; return u[0] * 10 + u[i] + r[0][0]; }
      public static int Again(int i) { var r = new[] { new bool[3], new bool[3] }; var t = r[1]; var u = r[1]; t[i] = true; u[0] = !u[0]; return (r[1][i] ? 10 : 0) + (r[1][0] ? 1 : 0) + (r[0][i] ? 100 : 0); }
    }
    """;

  /// <summary>Test design 2 and 3: rows that are shared for another reason, as they may be <c>null</c> or had a name before.</summary>
  private const string Pointers = """
    using System.Collections.Generic;
    public static class Pointers {
      public static int Unknown(int i) { var r = new int[3][]; for (var k = 0; k < 3; ++k) r[k] = new int[(i & 3) + 1]; for (var k = 0; k < 3; ++k) { var t = r[k]; for (var j = 0; j < t.Length; ++j) t[j] += k * 7 + j; } return r[2][i] * 100 + r[1][0]; }
      public static ushort Grows(int i) { var p = new List<ushort>(); p.Add((ushort)i); var q = new List<ushort>(); q.Add(2); var r = new List<List<ushort>>(); r.Add(p); r.Add(q); for (var k = 0; k < 30; ++k) { var t = r[k & 1]; t.Add((ushort)k); t[0]++; } return (ushort)(r[0][15] + p[15]); }
    }
    """;

  /// <summary>Test design 4 and 5: the row of each name may be replaced, kept or let go while the name is used, so both share it.</summary>
  private const string Shared = """
    using System;
    using System.Collections.Generic;
    public sealed class Keeper {
      private byte[][] _own; public short[][] Rows; private long[][] _put; private List<uint[]> _list = new List<uint[]>();
      public Keeper(int i) { _own = new[] { new byte[] { 1, 2 }, new byte[] { 3, 4 } }; Rows = new[] { new short[] { (short)i, 2 }, new short[] { 3, 4 } }; _put = new[] { new long[] { i, 2 }, new long[] { 3, 4 } }; _list.Add(new uint[] { 1, 2 }); }
      private void Swap() { _own = new[] { new byte[] { 50, 51 }, new byte[] { 52, 53 } }; }
      private void Put() { _put[1] = new long[] { 70, 71 }; }
      public int Swapped(int i) { var t = _own[1]; Swap(); t[0] += (byte)i; return t[0] * 100 + _own[1][0]; }
      public long Stored(int i) { var t = _put[1]; Put(); t[0] += i; return t[0] * 100 + _put[1][0]; }
      public uint Grown(int i) { var t = _list[0]; for (var k = 0; k < 40; ++k) _list.Add(new uint[] { (uint)k, 3 }); t[0] += (uint)i; return t[0] * 100 + _list[0][0]; }
    }
    public sealed class Around { public Keeper Inner; public Around(int i) { Inner = new Keeper(i); } }
    public static class Shared {
      private static void PutRow(int[][] r, int i) { r[1] = new[] { i, i }; }
      private static void Other(ref ulong[] x) { x = new ulong[] { 99, 98 }; }
      private static void Others(ref float[][] x) { x = new[] { new float[] { 77, 2 }, new float[] { 3, 4 } }; }
      public static int ByCall(int i) { var r = new[] { new[] { i, 2 }, new[] { 3, 4 } }; var t = r[1]; PutRow(r, 60); t[0] += 5; return t[0] * 100 + r[1][0]; }
      public static double Whole(int i) { var r = new[] { new double[] { i, 2 }, new double[] { 3, 4 } }; var t = r[1]; r = new[] { new double[] { 7, 8 }, new double[] { 9, 1 } }; t[0] += 5; return t[0] * 100 + r[1][0]; }
      public static int ByClosure(int i) { var r = new[] { new sbyte[] { (sbyte)i, 2 }, new sbyte[] { 3, 4 } }; Action f = () => { r[1] = new sbyte[] { 80, 81 }; }; var t = r[1]; f(); t[0] += 5; return t[0] * 100 + r[1][0]; }
      public static ulong ByReference(int i) { var r = new[] { new ulong[] { (ulong)i, 2 }, new ulong[] { 3, 4 } }; var t = r[0]; Other(ref r[0]); t[0] += 5; return t[0] * 100 + r[0][0]; }
      public static float WholeByReference(int i) { var r = new[] { new float[] { i, 2 }, new float[] { 3, 4 } }; var t = r[0]; Others(ref r); t[0] += 5; return t[0] * 100 + r[0][0]; }
      public static int Field(int i) => new Keeper(i).Swapped(i);
      public static long FieldRow(int i) => new Keeper(i).Stored(i);
      public static uint FieldList(int i) => new Keeper(i).Grown(i);
      public static int LetGo(int i) { var o = new Around(i); var t = o.Inner.Rows[1]; o.Inner = new Keeper(i + 1); t[0] += 5; return t[0] * 100 + o.Inner.Rows[1][0]; }
      public static int Removed(int i) { var r = new List<char[]>(); r.Add(new[] { (char)i, 'b' }); r.Add(new[] { 'c', 'd' }); var t = r[0]; r.RemoveAt(0); t[0]++; return t[0] * 100 + r[0][0]; }
      public static int Kept(int i) { var r = new[] { new ushort[] { (ushort)i, 2 }, new ushort[] { 3, 4 } }; var t = r[1]; var k = new[] { t, t }; k[0][0] += 5; return t[0] * 100 + r[1][0]; }
      public static int Given(int i) { var r = new[] { new bool[] { i > 0, true }, new bool[] { false, true } }; var t = r[1]; var u = t; u[0] = !u[1]; u[1] = false; return (t[1] ? 1 : 0) + (r[1][1] ? 10 : 0) + (r[0][0] ? 100 : 0); }
    }
    """;

  /// <summary>Test design 6: what is taken for good beside a reference.</summary>
  private const string Taken = """
    public static class Taken {
      private static int[][] New(int i) => new[] { new[] { i, 2 }, new[] { 3, i } };
      public static int SameRow(int i) { var r = New(i); var t = r[0]; int[] x = { 1, 2 }; x[0]++; x = r[0]; x[0] += 7; var s = t[0] * 100 + x[0]; t[1] = 9; return s * 10 + x[1]; }
      public static int AnotherRow(int i) { var r = New(i); var t = r[0]; int[] x = { 1, 2 }; x[0]++; x = r[1]; x[0] += 7; t[0]++; return t[0] * 100 + x[0]; }
      public static int UnknownRow(int i) { var r = New(i); var t = r[i & 1]; int[] x = { 1, 2 }; x[0]++; x = r[1]; x[0] += 7; t[0]++; return t[0] * 100 + x[0]; }
      public static int OutOfOne(int i) { var c = new[] { New(i), New(i + 1) }; var m = c[0]; int[] x = { 1, 2 }; x[1]--; x = m[1]; x[0] += 5; return c[0][1][0] * 100 + x[0]; }
      public static int WithItsContainer(int i) { var c = new[] { New(i), New(i + 1) }; var t = c[0][1]; var m = c[1]; m = c[0]; m[1][0] += 3; t[0] += 5; return m[1][0] * 100 + t[0]; }
    }
    """;

  private static string BehindTheHelpers(string source) => source[source.IndexOf("\n} // namespace\n", StringComparison.Ordinal)..];

  [Test, Category("Slow")]
  public void ANameThatOnlyLooksIntoARow_IsAReference([Values] CppStandard standard) {
    var source = BehindTheHelpers(Check(Referred, standard));
    Assert.Multiple(() => {
      Assert.That(source, Does.Not.Contain("std::shared_ptr<std::vector"));
      Assert.That(source, Does.Contain("auto& t = r[1];").And.Contain("auto& m = c[1];").And.Contain("const auto& u = r[1];").And.Contain("std::array<std::array<Kind, 2>, 1> r"));
      Assert.That(Regex.Matches(source, @"^ +[^/\n]*\b(t|u|m)\b = (ply_at\(|\w+\[)", RegexOptions.Multiline).Where(name => !name.Value.Contains("auto& ", StringComparison.Ordinal)), Is.Empty);
    });
  }

  [Test, Category("Slow")]
  public void ANameOfASharedRow_IsAReferenceToItsPointer([Values] CppStandard standard) {
    var source = BehindTheHelpers(Check(Pointers, standard));
    Assert.That(source, Does.Match(@"const auto& t = r\[k\w*\];").And.Match(@"\(\*t\)\[j\w*\] \+= ").And.Contain("t->push_back("));
  }

  [Test, Category("Slow")]
  public void ANameWhoseRowMayBeReplaced_SharesIt([Values] CppStandard standard) {
    var source = BehindTheHelpers(Check(Shared, standard));
    Assert.That(source, Does.Not.Match(@"auto& [tu]\b"));
  }

  [Test, Category("Slow")]
  public void ARowTakenBesideAReference_IsNotLost([Values] CppStandard standard) => Check(Taken, standard);

  /// <summary>Test design 9: a reference takes no room beside its row.</summary>
  [TestCase(512, true)]
  [TestCase(513, false)]
  public void AReference_TakesNoRoomOfTheFrame(int length, bool isInFrame) {
    var source = Source(ImportCSharp($$"""
      public static class Rooms {
        public static int F(int i) { var r = new[] { new int[{{length}}], new int[{{length}}] }; var t = r[1]; t[i] = i; return r[1][1] + r[0][0]; }
      }
      """), CppProfile.Cpp20);
    Assert.That(source, Does.Contain("auto& t = "));
    Assert.That(source.Contains($"std::array<std::array<std::int32_t, {length}>, 2> r", StringComparison.Ordinal), Is.EqualTo(isInFrame), source);
  }

  /// <summary>Test design 3, 4, 5 and 11: what no C# of the tests writes.</summary>
  [TestCase("read", true)]
  [TestCase("tested for null", true)]
  [TestCase("measured as a view", true)]
  [TestCase("bytes", true)]
  [TestCase("in a lambda called in place", true)]
  [TestCase("another row of a list", true)]
  [TestCase("put into a list", false)]
  [TestCase("declared twice", false)]
  [TestCase("bound", false)]
  [TestCase("variable bound", false)]
  [TestCase("rows copied", false)]
  [TestCase("rows of a view copied", false)]
  [TestCase("rows cleared", false)]
  [TestCase("rows filled", false)]
  [TestCase("bytes copied", true)]
  [TestCase("list set", false)]
  [TestCase("list grown", false)]
  [TestCase("out of a call", false)]
  [TestCase("out of a map", false)]
  [TestCase("variable of a loop", false)]
  [TestCase("iterator", false)]
  [TestCase("async", false)]
  public void ARow_IsReferredToWhereItStays(string use, bool isReference) {
    var (row, rows, list, map) = (IrType.Array(IrType.U8), IrType.Array(IrType.Array(IrType.U8)), IrType.List(IrType.Array(IrType.U8)), IrType.Map(IrType.I32, IrType.Array(IrType.U8), MapOrder.Insertion));
    var (r, s, l, m, t) = (L("r", rows), L("s", rows), L("l", list), L("m", map), L("t", row));
    IrExpr Listed() => new IrCollection(IrCollectionOp.ListGet, row, [R(l), I(0)]);
    IrStmt Do(IrExpr value) => new IrExprStmt(value);
    var load = use switch {
      "another row of a list" or "list set" or "list grown" => Listed(),
      "out of a call" => new IrArrayLoad(new IrCall("rows", rows, []), I(0)),
      "out of a map" => new IrCollection(IrCollectionOp.MapGet, row, [R(m), I(0)]),
      _ => new IrArrayLoad(R(r), I(0))
    };
    IrExpr Look() => new IrArrayLoad(R(t), I(1));
    var made = new IrNewArray(row, I(2));
    IrStmt[] behind = use switch {
      "tested for null" => [Do(new IrIsNull(R(t)))],
      "measured as a view" => [Do(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [R(t)])]))],
      "bytes" => [Do(new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.U16, [R(t), I(0)]))],
      "in a lambda called in place" => [Do(new IrInvoke(IrType.U8, new IrLambda(IrType.Function(IrType.U8), [t], [], [], Block(new IrReturn(Look()))), []))],
      "put into a list" => [Do(new IrCollection(IrCollectionOp.ListOf, list, [R(t)]))],
      "declared twice" => [new IrBlock([new IrDeclare(t, made)])],
      "bound" => [Do(new IrArrayLength(new IrBind(t, made)))],
      "variable bound" => [Do(new IrArrayLength(new IrBind(r, R(s))))],
      "rows copied" => [Do(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [R(s), I(0), R(r), I(0), I(1)]))],
      "rows of a view copied" => [Do(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(s), View(r)]))],
      "rows cleared" => [Do(new IrIntrinsic(IrIntrinsicOp.ArrayClear, IrType.Void, [R(r), I(0), I(1)]))],
      "rows filled" => [Do(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [R(r), made, I(0), I(1)]))],
      "bytes copied" => [Do(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [new IrArrayLoad(R(s), I(0)), I(0), R(t), I(0), I(1)]))],
      "list set" => [Do(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(l), I(0), made]))],
      "list grown" => [Do(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(l), made]))],
      "variable of a loop" => [new IrForEachCollection(new IrNewArray(rows, I(1)), EnumerationMode.Live, r, null, Block())],
      "iterator" => [new IrYield(Look())],
      _ => []
    };
    var type = use == "iterator" ? IrType.Sequence(IrType.U8, true) : use == "async" ? IrType.Async(IrType.U8) : IrType.U8;
    var function = Function("f", type, [r, s, l, m], [new IrDeclare(t, load), .. behind, .. use == "iterator" ? Array.Empty<IrStmt>() : [new IrReturn(Look())]]);
    var module = new IrModule("Rows", [function, Function("rows", rows, [], [new IrReturn(new IrNewArray(rows, I(1)))])]);
    Assert.That(new CppRowReferences(module).Of("f", t), isReference ? Is.SameAs(load) : Is.Null);

    static IrExpr View(IrLocal local) => new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(local.Type.Element!), [R(local)]);
  }

}
