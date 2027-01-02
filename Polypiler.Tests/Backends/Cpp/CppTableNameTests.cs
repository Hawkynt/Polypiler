using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The tables that have several names (#4807) are constants. The oracle is the interpreter of the IR beside the program g++
/// compiles, each index around the bounds.
/// </summary>
[TestFixture]
public sealed class CppTableNameTests {

  private const string Made = "private static int[] Made(int n, int k) { var t = new int[n]; for (var i = 0; i < n; ++i) t[i] = i * 3 + k; return t; } ";

  /// <summary>Test design 1 and 2: a second name, one of that one, a list of tables of the module and of functions, a row that is read and dropped.</summary>
  [Test, Category("Slow")]
  public void TablesWithSeveralNames_AreConstants([Values] CppStandard standard) {
    var source = Check($$"""
      public static class Names {
        {{Made}}
        private static int[] _a = Made(4, 0), _second = _a, _third = _second;
        private static byte[] _box0 = { 3, 1, 2 }, _box1 = { 7, 9, 8 };
        private static byte[][] _boxes = { _box0, _box1 };
        private static int[] _b = { 50, 60, 70, 80 };
        private static byte[][] _rows = { new byte[] { 1, 2 }, new byte[] { 3, 4 } };
        public static int Second(int i) => _second[i] * 100 + _a[i] + _third[1];
        public static int Boxes(int i) => _boxes[i & 1][i] + _box1[1] * 10;
        public static int Listed(int i) { var lists = new[] { _b, _a }; return lists[i][1] + lists[1][i] + _b[0]; }
        public static int Turned(int i) { var lists = new[] { _a, _b }; return lists[i & 1][i]; }
        public static int Dropped(int i) { for (var k = 0; k < _rows.Length; ++k) _ = _rows[k]; return _rows[i][1]; }
      }
      """, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("constexpr std::array<std::int32_t, 4> ply_g_a = {0, 3, 6, 9};"));
      Assert.That(source, Does.Not.Contain("ply_g_second").And.Not.Contain("ply_g_third").And.Not.Contain("ply_g_box0"));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint8_t, 3>, 2> ply_g_boxes = {{{3u, 1u, 2u}, {7u, 9u, 8u}}};"));
      Assert.That(source, Does.Contain("static constexpr std::array<std::array<std::int32_t, 4>, 2> lists = {{ply_g_b, ply_g_a}};"));
      Assert.That(source, Does.Contain("static constexpr std::array<std::array<std::int32_t, 4>, 2> lists = {{ply_g_a, ply_g_b}};"));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint8_t, 2>, 2> ply_g_rows = {{{1u, 2u}, {3u, 4u}}};"));
    });
  }

  /// <summary>Test design 3, 4 and 6: what is written or returned through one of the names, or given another value, keeps them all.</summary>
  [TestCase("private static int[] _a = { 1, 2 }, _b = _a; public static int F(int n) { _b[0] = n; return _a[0]; }", TestName = "WrittenThroughASecondName")]
  [TestCase("private static int[] _a = { 1, 2 }, _b = _a; public static int[] F(int n) => _b;", TestName = "ReturnedByASecondName")]
  [TestCase("private static int[] _a = { 1, 2 }; private static int[][] _t = { _a, _a }; public static int F(int n) { _t[0][1] = n; return _t[1][1]; }", TestName = "OneRowTwice")]
  [TestCase("private static int[] _a = { 1, 2 }; private static int[][] _t = { _a }, _u = { _a }; public static int F(int n) => _t[0][n] + _u[0][n];", TestName = "OneRowInTwoLists")]
  [TestCase("private static int[] _a = { 1, 2 }, _b = { 3, 4, 5 }; private static int[][] _t = { _a, _b }; public static int F(int n) => _t[n][1];", TestName = "RowsOfTwoLengthsByName")]
  [TestCase("private static int[] _a = { 1, 2 }; private static int[][] _t = { _a, new[] { 4, 5 } }; public static int F(int n) => _t[n][1];", TestName = "ANameBesideNumbers")]
  [TestCase("private static int[] _a = { 1, 2 }, _b = { 3, 4 }; private static int[][] _t = { _a, _b }; public static int F(int n) { _a[1] = n; return _t[0][1]; }", TestName = "AWrittenRowByName")]
  public void NamesThatMayDiffer_AreKept(string members) {
    var module = ImportCSharp($"public static class C {{ {members} }}");
    Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
  }

  /// <summary>Test design 4: a variable that is given another list, by either name.</summary>
  [TestCase("A")]
  [TestCase("B")]
  public void ANameOfAnotherList_IsKept(string assigned) {
    var module = JavaScriptFrontend.Import("m.js", $"let A = [1, 2]; let B = A;\nexport function f(n) {{ if (n > 1) {assigned} = [n, 3]; return A[0] * 10 + B[0]; }}\n").Module!;
    Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
  }

  /// <summary>Test design 3 and 6: a list a function makes is a list of arrays where it is written, or one of its rows is written, returned or of another length.</summary>
  [TestCase("public static int F(int n) { var t = new[] { _a, _b }; return t[n][1]; }", true)]
  [TestCase("public static int F(int n) { var t = new[] { _a, _b }; t[n] = _b; return t[0][1]; }", false)]
  [TestCase("public static int F(int n) { var t = new[] { _a, _b }; _a[1] = n; return t[0][1]; }", false)]
  [TestCase("public static int F(int n) { var t = new[] { _a, _b }; return t[n][1]; } public static int[] G() => _b;", false)]
  [TestCase("public static int F(int n) { var t = new[] { _a, _c }; return t[n][1]; }", false)]
  [TestCase("public static int F(int n) { var t = new[] { _a, _b }; if (n > 1) t = new[] { _b, _a }; return t[0][1]; }", false)]
  public void AListAFunctionMakes_IsATableWhereItsRowsAre(string function, bool isTable) {
    var module = Legalize(ImportCSharp($"public static class C {{ private static int[] _a = {{ 1, 2 }}, _b = {{ 3, 4 }}, _c = {{ 5, 6, 7 }}; {function} }}"), CppProfile.Cpp20);
    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains("static constexpr std::array<std::array<std::int32_t, 2>, 2> t = {{ply_g_a, ply_g_b}};", StringComparison.Ordinal), Is.EqualTo(isTable), source);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"c.hpp\"\n#include <iostream>\nint main() { std::cout << c::f(1); }\n"), Is.EqualTo($"{Eval(module, "F", 1)}"));
  }

  private const string Box = """
    function bytes(text) { const t = []; for (let i = 0; i < text.length; i += 2) t.push(parseInt(text.substring(i, i + 2), 16)); return t; }
    function inverted(box) { const t = new Array(4); for (let i = 0; i < 4; i++) t[box[i]] = i; return t; }
    const A = bytes("03000201"); Object.freeze(A);
    const B = inverted(A); Object.freeze(B);
    const C = [5, 6, 7, 8];
    const D = [[1, 2], [3, 4]];
    export class Box {
      static A = A; static B = B; static C = C; static D = D;
      constructor() { this.n = 1; }
      /** @param {int32} i @returns {number} */
      at(i) { const boxes = [A, B]; return boxes[i % 2][i & 3] + this.n; }
      /** @param {int32} i @returns {number} */
      row(i) { return C[i & 3] * 10 + D[i & 1][1]; }
    }
    /** @param {int32} i @returns {number} */
    export function f(i) { const box = new Box(); return box.at(i) * 100 + box.row(i); }

    """;

  /// <summary>Test design 5: a static field has a copy, whose type in the header stays; a computed table stands beside the variable the field was declared with.</summary>
  [Test, Category("Slow")]
  public void ATableAStaticFieldNames_IsAConstant([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(JavaScriptFrontend.Import("m.js", Box).Module!, profile);
    var source = Source(module, profile);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain(" ply_g_a_table = {3"));
      Assert.That(source, Does.Contain("4>, 2> boxes = {{ply_g_a_table, ply_g_b_table}};"));
      Assert.That(source, Does.Match(@"constexpr std::array<[\w:]+, 4> ply_g_c = \{5"));
      Assert.That(source, Does.Match(@"std::vector<[\w:]+> Box::\w+ = std::vector<[\w:]+>\(ply_g_c\.begin\(\), ply_g_c\.end\(\)\);"));
      Assert.That(source, Does.Match(@"Box::\w+ = \{std::vector<[\w:]+>\(ply_g_d\[0\]\.begin\(\), ply_g_d\[0\]\.end\(\)\), "));
    });
    var output = CompileAndRun(module, profile, "#include \"m.hpp\"\n#include <iostream>\nint main() { for (int i = 0; i < 4; ++i) std::cout << m::f(i) << ' '; }\n");
    Assert.That(output, Is.EqualTo(string.Concat(Enumerable.Range(0, 4).Select(i => FormattableString.Invariant($"{Eval(module, "f", i)} ")))));
  }

  /// <summary>Test design 1: a list made from an array of names is the table that array is.</summary>
  [Test]
  public void AListMadeFromNames_IsAConstant() {
    var module = Legalize(ImportCSharp("using System.Collections.Generic; public static class C { private static int[] _a = { 1, 2 }, _b = { 3, 4 }; private static List<int[]> _t = new List<int[]>(new[] { _a, _b }); public static int F(int n) => _t[n][1] * 10 + _a[n]; }"), CppProfile.Cpp20);
    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint8_t, 2>, 2> ply_g_t = {{{1u, 2u}, {3u, 4u}}};"));
    Assert.That(Eval(CppComputedTables.Run(module), "F", 1), Is.EqualTo(Eval(module, "F", 1)));
  }

  private const string Script = """
    const A = [1, 2, 3, 4]; const B = [5, 6, 7, 8]; const BOXES = [A, B];
    const C = [9, 8, 7, 6]; const SECOND = C; const SUM = SECOND[1] + SECOND[2];
    const D = [4, 3, 2, 1]; const E = [2, 4, 6, 8]; const G = [3, 5, 7, 9]; const H = G;
    const K = [6, 1, 6, 2]; const L = [8, 3, 8, 4];
    let last = 0;
    let lists = [H, D];
    class Mixer {
      constructor() { this.n = 1; }
      /** @param {number[]} t @param {int32} i @returns {number} */
      mix(t, i) { return t[i & 3] + this.n; }
      /** @param {int32} i @returns {number} */
      run(i) { return this.mix(E, i); }
    }
    /** @param {number[]} t @param {int32} i @returns {number} */
    function at(t, i) { return t[i & 3] * 3; }
    /** @param {int32} i @returns {number} */
    function own(i) { const made = [K, L]; return at(made[i & 1], i) + made[1][i & 3]; }
    /** @param {int32} i @returns {number} */
    export function f(i) { last = i; if (i > 2) lists = [D, D]; const m = new Mixer(); return (m.run(i) + at(SECOND, i) + at(BOXES[1], i) + BOXES[i & 1][i & 3] + own(i)) * 100 + SUM + last + lists[0][1]; }

    """;

  /// <summary>Test design 1, 2 and 4: names and lists of a script beside a number computed by a second name, a variable a function assigns and a list that is given another value.</summary>
  [Test, Category("Slow")]
  public void NamesOfAScript_AreConstants([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var result = JavaScriptFrontend.Import("m.js", Script);
    Assert.That(result.Diagnostics, Is.Empty);
    var module = Legalize(result.Module!, profile);
    var source = Source(module, profile);
    Assert.Multiple(() => {
      Assert.That(source, Does.Match(@"constexpr std::array<std::array<[\w:]+, 4>, 2> ply_g_boxes = \{\{\{1"));
      Assert.That(source, Does.Not.Contain("ply_g_second"));
    });
    var output = CompileAndRun(module, profile, "#include \"m.hpp\"\n#include <iostream>\nint main() { for (int i = 0; i < 5; ++i) std::cout << m::f(i) << ' '; }\n");
    Assert.That(output, Is.EqualTo(string.Concat(Enumerable.Range(0, 5).Select(i => FormattableString.Invariant($"{Eval(module, "f", i)} ")))));
  }

  /// <summary>Test design 1 and 2: the module with one name for each table is a valid one that computes the same.</summary>
  [Test]
  public void NamesOfAScript_AreJoined() {
    var module = JavaScriptFrontend.Import("m.js", Script).Module!;
    var computed = CppComputedTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
      Assert.That(computed.Globals.Select(global => global.Name), Has.None.EqualTo("SECOND").And.None.EqualTo("A").And.None.EqualTo("B"));
      foreach (var i in Enumerable.Range(0, 5))
        Assert.That(Eval(computed, "f", i), Is.EqualTo(Eval(module, "f", i)), $"f({i})");
    });
  }

  /// <summary>Test design 5: the module writes into the field, which is the array of the variable then.</summary>
  [Test]
  public void ATableAStaticFieldIsWrittenThrough_IsNone() {
    var result = JavaScriptFrontend.Import("m.js", Box.Replace("Object.freeze(A);", "").Replace("Object.freeze(B);", "") + "/** @param {int32} i @returns {number} */\nexport function set(i) { Box.A[0] = i; Box.C[1] = i; return f(0); }\n");
    Assert.That(result.Diagnostics, Is.Empty);
    var module = result.Module!;
    var computed = CppComputedTables.Run(module);
    var tables = new CppTables(computed);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
      Assert.That(computed.Globals.Select(global => global.Name), Has.None.EqualTo("ATable"));
      Assert.That(tables.Holds(computed.Globals.Single(global => global.Name == "C")), Is.False);
      Assert.That(Eval(computed, "set", 2), Is.EqualTo(Eval(module, "set", 2)));
    });
  }

  /// <summary>Test design 4 and 5: a second name, or a list, that a static field names stays with the class.</summary>
  [TestCase("const A = [1, 2], B = A;", "B[i & 1]")]
  [TestCase("const A = [1, 2], C = [3, 4], B = [A, C];", "B[1][i & 1] + A[0]")]
  public void ANameAStaticFieldHas_IsKept(string tables, string read) {
    var module = JavaScriptFrontend.Import("m.js", $"{tables}\nexport class Box {{ static B = B; }}\n/** @param {{int32}} i @returns {{number}} */\nexport function f(i) {{ return {read}; }}\n").Module!;
    Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
    module = Legalize(module, CppProfile.Cpp20);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"m.hpp\"\n#include <iostream>\nint main() { std::cout << m::f(1); }\n"), Is.EqualTo(FormattableString.Invariant($"{Eval(module, "f", 1)}")));
  }

  /// <summary>The name of a table beside a variable is one nothing else has.</summary>
  [Test]
  public void ATableBesideItsVariable_HasANameOfItsOwn() {
    var computed = CppComputedTables.Run(JavaScriptFrontend.Import("m.js", Box + "const ATable = 4;\nexport function g() { return ATable; }\n").Module!);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
      Assert.That(computed.Globals.Concat<object>(computed.Constants).Select(each => each is IrGlobal global ? global.Name : ((IrModuleConst)each).Name), Is.Unique.And.Some.EqualTo("ATable_"));
    });
  }

  /// <summary>A view of a row needs no variable that holds the row, as Hierocrypt reads its constants; the rows are written down.</summary>
  [Test, Category("Slow")]
  public void AViewOfARow_IsOneOfTheConstant([Values] CppStandard standard) {
    var source = Check("""
      public static class Keys {
        private static byte[][] _rounds = { new byte[] { 1, 2, 3 }, new byte[] { 4, 5, 6 } };
        private static byte[] Mixed(byte[] a, byte[] b) { var c = new byte[3]; for (var i = 0; i < 3; ++i) c[i] = (byte)(a[i] ^ b[i]); return c; }
        public static int Round(int n) { var state = new byte[] { 9, 9, 9 }; for (var i = 0; i < 2; ++i) { var key = _rounds[i]; state = Mixed(state, key); state[i] += key[2]; } return state[n] + _rounds[n & 1][0]; }
      }
      """, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint8_t, 3>, 2> ply_g_rounds = {{{1u, 2u, 3u}, {4u, 5u, 6u}}};"));
      Assert.That(source, Does.Not.Contain("key_array"));
    });
  }

}
