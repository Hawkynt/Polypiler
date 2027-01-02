using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The tables a module computes from constants when it is loaded (#4656) are constants. The oracle of the values is the
/// program itself: each index is read from the table and from an array the same function, compiled by g++, makes at run time.
/// </summary>
[TestFixture]
public sealed class CppComputedTableTests {

  /// <summary>Test design 1, 3 and 6: every type of element, a table of another table and of a text, every index around the bounds.</summary>
  private const string Computed = """
    using System;
    public static class Computed {
      private static uint[] _words = Words(8, 0x9E3779B9u);
      private static byte[] _bytes = Bytes("00017f80ff10a5");
      private static byte[] _box = { 3, 0, 2, 1 };
      private static int[] _inverse = Inverted(_box);
      private static ulong[] _wide = Wide(5);
      private static long[] _longs = Signed(5);
      private static double[] _reals = Reals(6);
      private static float[] _singles = Singles(4);
      private static bool[] _truths = Truths(7);
      private static int[] _once = Squares(6), _twice = Doubled(_once, 1u);
      private static uint[] Words(int n, uint k) { var t = new uint[n]; for (var i = 0; i < n; ++i) t[i] = (uint)(i + 1) * k; return t; }
      private static byte[] Bytes(string s) { var t = new byte[s.Length / 2]; for (var i = 0; i < t.Length; ++i) t[i] = (byte)(Digit(s[2 * i]) * 16 + Digit(s[2 * i + 1])); return t; }
      private static int Digit(char c) => c <= '9' ? c - '0' : c - 'a' + 10;
      private static int[] Inverted(byte[] box) { var t = new int[box.Length]; for (var i = 0; i < t.Length; ++i) t[box[i]] = i; return t; }
      private static ulong[] Wide(int n) { var t = new ulong[n]; for (var i = 0; i < n; ++i) t[i] = ulong.MaxValue - (ulong)i; return t; }
      private static long[] Signed(int n) { var t = new long[n]; for (var i = 0; i < n; ++i) t[i] = long.MinValue + i; return t; }
      private static double[] Reals(int n) { var t = new double[n]; for (var i = 0; i < n; ++i) t[i] = i == 5 ? -0.0 : 1.0 / (i - 1); return t; }
      private static float[] Singles(int n) { var t = new float[n]; for (var i = 0; i < n; ++i) t[i] = 0.1f * i; return t; }
      private static bool[] Truths(int n) { var t = new bool[n]; for (var i = 0; i < n; ++i) t[i] = i % 3 == 0; return t; }
      private static int[] Squares(int n) { var t = new int[n]; for (var i = 0; i < n; ++i) t[i] = i * i; return t; }
      private static int[] Doubled(int[] a, uint by) { var t = new int[a.Length]; for (var i = 0; i < t.Length; ++i) t[i] = a[i] << (int)by; return t; }
      public static uint Word(int i) => _words[i] ^ Words(8, 0x9E3779B9u)[i];
      public static int Byte(int i) => _bytes[i] - Bytes("00017f80ff10a5")[i];
      public static int Box(int i) => _inverse[_box[i]] - i;
      public static ulong WideAt(int i) => _wide[i] ^ Wide(5)[i];
      public static long SignedAt(int i) => _longs[i] ^ Signed(5)[i];
      public static long Real(int i) => BitConverter.DoubleToInt64Bits(_reals[i]) ^ BitConverter.DoubleToInt64Bits(Reals(6)[i]);
      public static int Single(int i) => BitConverter.SingleToInt32Bits(_singles[i]) ^ BitConverter.SingleToInt32Bits(Singles(4)[i]);
      public static int Truth(int i) => _truths[i] == Truths(7)[i] ? 0 : 1;
      public static int Twice(int i) => _twice[i] - 2 * i * i;
      public static int Known(int i) { var s = 0u; for (var k = 0; k < _words.Length; ++k) s += _words[k]; return (int)(s % 1000u) + i; }
    }
    """;

  [Test, Category("Slow")]
  public void ATableComputedFromConstants_IsAConstant([Values] CppStandard standard) {
    var source = Check(Computed, standard);
    Assert.Multiple(() => {
      foreach (var table in new[] { "std::uint32_t, 8> ply_g_words", "std::uint8_t, 7> ply_g_bytes", "std::uint8_t, 4> ply_g_box", "std::uint8_t, 4> ply_g_inverse", "std::uint64_t, 5> ply_g_wide", "std::int64_t, 5> ply_g_longs", "double, 6> ply_g_reals", "float, 4> ply_g_singles", "bool, 7> ply_g_truths" })
        Assert.That(source, Does.Contain($"constexpr std::array<{table} = {{"));
      Assert.That(source, Does.Contain("ply_g_inverse = {1u, 3u, 2u, 0u};"));
      // It is given an array of its own type, and is another one (#4790).
      Assert.That(source, Does.Contain("constexpr std::array<std::uint8_t, 6> ply_g_twice = {0u, 2u, 8u, 18u, 32u, 50u};"));
      Assert.That(source, Does.Contain("+= ply_g_words[k]").Or.Contain("ply_g_words[k];"));
    });
  }

  private const string Filler = "private static int[] Made(int n) { var t = new int[n]; for (var i = 0; i < n; ++i) t[i] = i * 3; return t; } ";

  /// <summary>A slice of a computed table is a view of the constant where it is only read (#4592), and a copy where it is written.</summary>
  [Test, Category("Slow")]
  public void ASliceOfAComputedTable_IsAViewOfTheConstant([Values] CppStandard standard) {
    var source = Check($$"""
      using System;
      public static class Parts {
        {{Filler}}
        private static int[] _t = Made(8);
        public static int Read(int n) { var part = _t.AsSpan(n, 3).ToArray(); return part[0] * 100 + part[1] * 10 + part[2] + part.Length; }
        public static int Written(int n) { var copy = _t.AsSpan(1, 3).ToArray(); copy[0] = n; return copy[0] * 10 + _t[1]; }
      }
      """, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("constexpr std::array<std::int32_t, 8> ply_g_t = {0, 3, 6, 9, 12, 15, 18, 21};"));
      Assert.That(source, Does.Match(@"[Ss]pan<const std::int32_t> part = "));
      Assert.That(source, Does.Contain("std::vector<std::int32_t> copy = "));
    });
  }

  private const string Rows = """
    private static int[] Row(int n, int k) { var t = new int[n]; for (var i = 0; i < n; ++i) t[i] = i * 3 + k; return t; }
    private static int[][] Square(int n, int k) { var t = new int[n][]; for (var i = 0; i < n; ++i) t[i] = Row(k, i * 100); return t; }
    """;

  /// <summary>#4790, test design 1 and 6: rows of words and bytes, rows of rows, a table of another one's rows, each index around the bounds.</summary>
  [Test, Category("Slow")]
  public void ATableOfRows_IsAConstant([Values] CppStandard standard) {
    var source = Check($$"""
      using System;
      public static class Rows {
        {{Rows}}
        private static byte[][] Bytes(int n) { var t = new byte[n][]; for (var i = 0; i < n; ++i) t[i] = new byte[] { (byte)(i * 77), (byte)(255 - i) }; return t; }
        private static ulong[][][] Deep() { var t = new ulong[2][][]; for (var i = 0; i < 2; ++i) t[i] = new ulong[][] { new ulong[] { ulong.MaxValue - (ulong)i }, new ulong[] { (ulong)i } }; return t; }
        private static int[][] Turned(int[][] a) { var t = new int[a[0].Length][]; for (var i = 0; i < t.Length; ++i) { t[i] = new int[a.Length]; for (var k = 0; k < a.Length; ++k) t[i][k] = a[k][i]; } return t; }
        private static int[][] _words = Square(3, 4), _turned = Turned(_words);
        private static byte[][] _bytes = Bytes(4);
        private static ulong[][][] _deep = Deep();
        private static int Sum(int[] row) { var s = 0; for (var i = 0; i < row.Length; ++i) s += row[i]; return s; }
        public static int Word(int i) => _words[i][i + 1] - Square(3, 4)[i][i + 1];
        public static int Outside(int i) => _words[1][i] - Square(3, 4)[1][i];
        public static int Across(int i) => _turned[i][1] - Turned(Square(3, 4))[i][1];
        public static int Byte(int i) => _bytes[i][i & 1] - Bytes(4)[i][i & 1];
        public static ulong DeepAt(int i) => _deep[i][0][0] - _deep[1][i][0] + (ulong)_deep.Length;
        public static int Given(int i) => Sum(_words[i]);
      }
      """, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::int32_t, 4>, 3> ply_g_words = {{{0, 3, 6, 9}, {100, 103, 106, 109}, {200, 203, 206, 209}}};"));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint8_t, 3>, 4> ply_g_turned = {{{0u, 100u, 200u}, "));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint8_t, 2>, 4> ply_g_bytes = "));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::array<std::uint64_t, 1>, 2>, 2> ply_g_deep = "));
    });
  }

  /// <summary>#4790, test design 3 to 5: rows a table has none for, and arrays another variable holds as well, where what is written to one is read from the other.</summary>
  [TestCase("private static int[][] _t = { Row(2, 0), Row(3, 0) }; public static int F(int n) => _t[n][1];", TestName = "RowsOfTwoLengths")]
  [TestCase("private static int[][] _t = Square(2, 0); public static int F(int n) => _t[n].Length;", TestName = "EmptyRows")]
  [TestCase("private static int[][] _t = Square(2, 2); public static int F(int n) { _t[n][1] = 9; return _t[1][1]; }", TestName = "AWrittenRow")]
  [TestCase("private static int[][] _t = Square(2, 2); public static int[] F(int n) => _t[n];", TestName = "AReturnedRow")]
  [TestCase("private static int[][] _t = Square(2, 2); private static void Set(int[] a) { a[0]++; } public static int F(int n) { Set(_t[n]); return _t[n][0]; }", TestName = "ARowGivenToAWriter")]
  [TestCase("private static int[] _a = { 1, 2 }; private static int[] _t = Same(_a); private static int[] Same(int[] a) => a; public static int F(int n) { _a[0] = n; return _t[0]; }", TestName = "TheArrayOfAnother")]
  [TestCase("private static int[] _a = { 1, 2 }; private static int[][] _t = Pair(_a); private static int[][] Pair(int[] a) => new[] { a, Row(2, 0) }; public static int F(int n) { _a[0] = n; return _t[0][0]; }", TestName = "ARowOfAnother")]
  [TestCase("public sealed class Box { public int[] Items = { 1, 2 }; } private static Box _b = new Box(); private static int[] _t = Of(_b); private static int[] Of(Box b) => b.Items; public static int F(int n) { _b.Items[0] = n; return _t[0]; }", TestName = "TheArrayOfAnObject")]
  public void RowsAndSharedArrays_AreMadeWhenTheProgramStarts(string members) {
    var module = ImportCSharp($"using System; public static class C {{ {Rows}{members} }}");
    Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
  }

  /// <summary>#4790, test design 3: a row that is null, which no source language writes into such a table yet.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void ATableWithoutOneOfItsRows_KeepsItsFunction(bool isWhole) {
    var (row, rows) = (IrType.Array(IrType.I32), IrType.Array(IrType.Array(IrType.I32)));
    var full = new IrIntrinsic(IrIntrinsicOp.ArrayOf, row, [I(4), I(5)]);
    var made = Function("made", rows, [], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ArrayOf, rows, [full, isWhole ? full : new IrNull(row)])));
    var table = new IrGlobal("table", rows, new IrCall("made", rows, []));
    var module = new IrModule("m", [made, Function("f", IrType.I32, [], new IrReturn(new IrArrayLoad(new IrArrayLoad(new IrGlobalRef(table), I(0)), I(1))))]) { Globals = [table] };
    Assert.That(CppTables.Lengths(CppComputedTables.Run(module).Globals.Single().Initializer), isWhole ? Is.EqualTo(new[] { 2, 2 }) : Is.Null);
  }

  /// <summary>Test design 4 and 5: what may write the array or keep it, and what is no value of its own.</summary>
  [TestCase("private static int[] _t = Made(8); public static int F(int n) { _t[n] = 9; return _t[1]; }", TestName = "Written")]
  [TestCase("private static int[] _t = Made(8); public static int[] F(int n) => _t;", TestName = "Returned")]
  [TestCase("private static int[] _t = Made(8); private static void Set(int[] a) { a[0]++; } public static int F(int n) { Set(_t); return _t[n]; }", TestName = "GivenToAWriter")]
  [TestCase("private static int[] _t = Made(0); public static int F(int n) => _t.Length + n;", TestName = "Empty")]
  [TestCase("private static int[] _t = Made(-1); public static int F(int n) => _t[n];", TestName = "Throwing")]
  [TestCase("private static int[] _t = Long(9000000); private static int[] Long(int n) { var t = new int[2]; for (var i = 0; i < n; ++i) t[i & 1] += i; return t; } public static int F(int n) => _t[n];", TestName = "TooManySteps")]
  [TestCase("private static byte[] _s = { 1, 2 }; private static int[] _t = Changed(_s); private static int[] Changed(byte[] a) { a[0] = 7; return new[] { a[1] * 2, 4 }; } public static int F(int n) => _t[n] + _s[0];", TestName = "ChangingAnother")]
  [TestCase("private static byte[] _s = { 1, 2 }; private static int _u = Changed(_s); private static int[] _t = Sum(_s); private static int Changed(byte[] a) { a[0] = 7; return 1; } private static int[] Sum(byte[] a) => new[] { a[0] + a[1], 4 }; public static int F(int n) => _t[n] + _u;", TestName = "OfOneThatIsChanged")]
  public void AnotherArray_IsMadeWhenTheProgramStarts(string members) {
    var module = ImportCSharp($"using System; public static class C {{ {Filler}{members} }}");
    Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
  }

  /// <summary>Test design 4: a variable that is given another list, by a function or by a function value.</summary>
  [TestCase("export function f(n) { if (n > 3) T = made(9); return T[n & 7]; }")]
  [TestCase("export function f(n) { const g = () => { T = made(9); }; if (n > 3) g(); return T[n & 7]; }")]
  public void AVariableGivenAnotherList_KeepsItsFunction(string function) {
    var module = JavaScriptFrontend.Import("m.js", "function made(n) { const t = []; for (let i = 0; i < n; i++) t.push(i * n); return t; }\nlet T = made(8);\n" + function).Module!;
    Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
  }

  /// <summary>A static field stays as its class declares it, with what its first value reads; a variable that is assigned beside a table still is.</summary>
  [Test]
  public void AStaticField_KeepsItsFunction() {
    var module = ImportCSharp("""
      public sealed class Box {
        public static int[] Own = Made(3);
        public static int At(int n) => Own[n];
        public static int[] Made(int n) { var t = new int[n]; for (var i = 0; i < n; ++i) t[i] = i * 3; return t; }
      }
      """);
    Assert.Multiple(() => {
      Assert.That(module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields), Is.Not.Empty);
      Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
    });
  }

  [Test]
  public void AVariableAssignedBesideATable_IsAssigned() {
    var module = ImportCSharp($"public static class C {{ {Filler}private static int[] _t = Made(4); private static int _n; public static int F(int n) {{ _n = n; return _t[_n] + _n; }} }}");
    var computed = CppComputedTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
      Assert.That(computed.Globals.Count(global => CppTables.Elements(global.Initializer) is not null), Is.EqualTo(1));
      Assert.That(Eval(computed, "F", 3), Is.EqualTo(12));
    });
  }

  /// <summary>Test design 2: the most elements, one more, and one more made from a text of as many characters.</summary>
  [TestCase("Made(1024)", true)]
  [TestCase("Made(1025)", false)]
  [TestCase("OfText(\"TEXT\"); private static int[] OfText(string s) => Made(s.Length)", true)]
  [TestCase("OfText(); private static int[] OfText() => Made(\"TEXT\".Length)", true)]
  [TestCase("OfText(Text); private const string Text = \"TEXT\"; private static int[] OfText(string s) => Made(s.Length)", true)]
  [TestCase("OfText(\"TEXT\"); private static int[] OfText(string s) => Made(s.Length + 1)", false)]
  public void ALongTable_IsWrittenDownWhereItsTextIsAsLong(string first, bool isWritten) {
    var module = ImportCSharp($"public static class C {{ {Filler}private static int[] _t = {first.Replace("TEXT", new string('x', CppComputedTables.Limit + 1))}; public static int F(int n) => _t[n]; }}");
    var computed = CppComputedTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(CppTables.Elements(computed.Globals.Single().Initializer), isWritten ? Has.Count.GreaterThanOrEqualTo(CppComputedTables.Limit) : Is.Null);
      Assert.That(computed.Functions.Select(function => function.Name), isWritten ? Is.EqualTo(new[] { "F" }) : Has.Some.EqualTo("Made"));
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
    });
  }

  /// <summary>#4790, test design 2: the elements of all rows count.</summary>
  [TestCase(256, true)]
  [TestCase(257, false)]
  public void ALongTableOfRows_KeepsItsFunction(int rows, bool isWritten) {
    var computed = CppComputedTables.Run(ImportCSharp($"public static class C {{ {Rows}private static int[][] _t = Square({rows}, 4); public static int F(int n) => _t[n][1]; }}"));
    Assert.That(CppTables.Lengths(computed.Globals.Single().Initializer), isWritten ? Is.EqualTo(new[] { rows, 4 }) : Is.Null);
  }

  /// <summary>#4790: a list of lists whose text is a named constant, as Khazad has it, with a table that is made from it.</summary>
  [Test]
  public void AListOfListsOfJavaScript_IsATable() {
    var module = JavaScriptFrontend.Import("m.js", $$"""
      const TEXT = Object.freeze(["{{string.Concat(Enumerable.Range(0, 600).Select(i => (i & 255).ToString("x2")))}}", "{{string.Concat(Enumerable.Range(0, 600).Select(i => (i * 7 & 255).ToString("x2")))}}"]);
      function rows(add) { const t = []; for (let r = 0; r < 2; r++) { const row = []; for (let i = 0; i < TEXT[r].length; i += 2) row.push((parseInt(TEXT[r].substring(i, i + 2), 16) + add) >>> 0); t.push(row); } return t; }
      const T = rows(1);
      export function f(r, i) { return T[r & 1][i & 511]; }
      """).Module!;
    var computed = CppComputedTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
      Assert.That(computed.Globals.Select(global => CppTables.Lengths(global.Initializer)).Last(), Is.EqualTo(new[] { 2, 600 }));
      foreach (var (row, index) in new[] { (0, 0), (0, 511), (1, 1), (1, 300) })
        Assert.That(Eval(computed, "f", row, index), Is.EqualTo(Eval(module, "f", row, index)));
    });
  }

  [Test]
  public void AListOfJavaScript_IsATable() {
    var module = JavaScriptFrontend.Import("m.js", """
      function words(text) { const t = []; for (let i = 0; i < text.length; i += 8) t.push(parseInt(text.substring(i, i + 8), 16) >>> 0); return t; }
      const K = words("428a2f9871374491");
      export function f(n) { return K[n & 1]; }
      """).Module!;
    // What another first value reads of the table is read of the new one.
    var table = module.Globals.Single();
    var second = new IrGlobal("second", table.Type.Element!, new IrCollection(IrCollectionOp.ListGet, table.Type.Element!, [new IrGlobalRef(table), I(1)]));
    module = module with { Globals = [table, second], Functions = [.. module.Functions, Function("g", second.Type, [], new IrReturn(new IrGlobalRef(second)))] };
    var computed = CppComputedTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
      Assert.That(CppTables.Elements(computed.Globals[0].Initializer), Has.Count.EqualTo(2));
      Assert.That(Eval(computed, "f", 1), Is.EqualTo(Eval(module, "f", 1)));
      Assert.That(Eval(computed, "g"), Is.EqualTo(Eval(module, "g")));
      Assert.That(CppComputedTables.Run(computed), Is.SameAs(computed));
    });
  }

  [Test]
  public void TheComputedTables_AreAnOptionOfTheLegalization() {
    var module = ImportCSharp($"public static class C {{ {Filler}private static int[] _t = Made(4); public static int F(int n) => _t[n]; }}");
    bool Calls(TargetPassOptions? passes) => CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes).Functions.Any(function => function.Name == "Made");
    Assert.Multiple(() => {
      Assert.That(CppEmitter.ComputedTables.Id, Is.EqualTo("O0002"));
      Assert.That(Calls(null), Is.False);
      Assert.That(Calls(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0002" } }), Is.True);
      Assert.That(Calls(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.True);
    });
  }

}
