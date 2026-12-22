using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// Arrays a variable holds as rows, and copies a function makes, that are written past their length (#2513): JavaScript grows
/// them (ECMA-262 §10.4.2.1), so a row written through its holder and a copy whose writes are not proven inside are lists, and
/// so are the arrays the holder takes - literals, <c>new Array</c>, results of a helper. Rows and copies whose writes are proven
/// inside stay fixed arrays. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptGrowingRowsTests {

  private const string Source = """
    /**
     * @param {uint32} n
     * @param {uint8} v
     * @returns {uint8[]}
     */
    function mk(n, v) { const a = new Array(n); for (let i = 0; i < n; ++i) a[i] = v; return a; }
    /** @param {uint8[]} key @param {int32} n */
    function expand(key, n) { const rk = key.slice(); for (let i = key.length; i < n; ++i) rk[i] = (rk[i - 1] + 3) & 255; return rk; }
    /** @param {uint8[]} key @param {int32} n */
    function expandFrom(key, n) { const rk = Array.from(key); for (let i = key.length; i < n; ++i) rk[i] = (rk[i - 1] * 2 + 1) & 255; return rk; }
    /** @param {uint8[]} key */
    function flip(key) { const s = key.slice(); for (let i = 0; i < key.length; ++i) s[i] = s[i] ^ 1; return s; }
    /** @param {int32} n */
    export function literalRows(n) {
      const tables = [];
      for (let k = 0; k < 2; ++k) { const table = [0]; tables.push(table); }
      for (let k = 0; k < 2; ++k) for (let r = 1; r < n; ++r) tables[k][r] = tables[k][r - 1] + k + r;
      return tables[1][n - 1] + tables[0].length * 1000;
    }
    /** @param {int32} n */
    export function helperRows(n) {
      const m = [];
      for (let r = 0; r < 3; ++r) { m[r] = mk(0, 0); for (let c = 0; c < n; ++c) m[r][c] = r + c; }
      return m[2][n - 1] + m[1].length * 1000;
    }
    /** @param {int32} n */
    export function newRows(n) {
      const m = [new Array(1), new Array(1)];
      m[0][0] = 7;
      for (let c = 0; c < n; ++c) m[1][c] = c * 2;
      return m[1][n - 1] + m[1].length * 1000;
    }
    /** @param {int32} n */
    export function insideRows(n) {
      const m = [[0, 0, 0], [0, 0, 0]];
      for (let r = 0; r < 2; ++r) for (let c = 0; c < m[r].length; ++c) m[r][c] = r + c + n;
      m[0][1] = n;
      return m[1][2] * 1000 + m[0][1];
    }
    /** @param {int32} n */
    export function hole(n) { const m = [[0]]; m[0][n] = 1; return m[0].length; }
    /** @param {int32} n */
    export function copied(n) { const rk = expand([1, 2, 3], n); return rk[n - 1] + rk.length * 1000; }
    /** @param {int32} n */
    export function copiedFrom(n) { const rk = expandFrom([1, 2, 3], n); return rk[n - 1] + rk.length * 1000; }
    /** @param {int32} n */
    export function flipped(n) { const s = flip([n & 255, 2]); return s[0] * 10 + s[1]; }
    /** @param {int32[][]} rows @param {int32} n */
    function addInto(rows, n) { rows[0][n] = 1; return rows[0].length; }
    /** @param {int32[]} row @param {int32} n */
    function wrapped(row, n) { const m = [row]; m[0][n] = 3; return m[0][n]; }
    /** @param {int32} n */
    export function param(n) { return addInto([[0, 0, 0]], n) * 10 + wrapped([4, 5], n); }
    /** @param {int32} n */
    export function literalRow(n) {
      const m = [[1, 2], [3, 4, 5]];
      for (let c = 0; c < m[0].length; ++c) m[0][c] += n;
      for (let c = 0; c < m[0].length; ++c) m[1][c] = c;
      return m[0][1] * 100 + m[1][1] * 10 + m[1].length;
    }
    /** @param {int32} n */
    export function mismatched(n) {
      const m = [[1, 2], [3, 4, 5]];
      for (let c = 0; c < m[1].length; ++c) m[0][c] = c + n;
      let r = 1;
      for (let c = 0; c < m[r].length; ++c) m[0][c] = c;
      return m[0].length * 10 + m[0][2];
    }
    /** @param {int32} n */
    export function front(n) {
      const m = [];
      const first = [1];
      m.push(first);
      for (let c = 0; c < n; ++c) m[0][c] = c + 1;
      return m[0][n - 1] + m[0].length * 100;
    }
    /** @param {int32} n */
    export function zero(n) { const s = [1, 2].slice(0); s[n] = 5; return s.length * 10 + s[n]; }
    function block4() { const b = [0, 0, 0, 0]; return b; }
    function zeros(r, c) { const m = []; for (let i = 0; i < r; ++i) { const row = []; for (let j = 0; j < c; ++j) row.push(0); m.push(row); } return m; }
    class Maker { row() { return [1, 2]; } }
    /** @param {int32} n */
    export function blocks(n) {
      const s = [];
      for (let i = 0; i < 2; ++i) s[i] = block4();
      for (let i = 0; i < 2; ++i) for (let j = 0; j < 4; ++j) s[i][j] = i * 10 + j + n;
      return s[1][3];
    }
    /** @param {int32} n */
    export function made(n) { const m = []; m.push(new Maker().row()); m[0][1] = n; return m[0][0] * 10 + m[0][1]; }
    /** @param {int32} n */
    export function halves(n) { const t = zeros(2, 2); t[1][1] = n / 2; return t[1][1] + t[0][0]; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;
  private static string _text = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("rows.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _text = LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content;
    _compiled = GeneratedCSharp.Compile(_text, false);
  }

  /// <summary>
  /// Happy path, equivalence classes and boundaries: rows made by a literal a variable holds, by a helper and by <c>new Array</c>,
  /// copies made by <c>slice</c> and <c>Array.from</c>, written up to the last index inside and past the length; rows and a copy
  /// written inside only.
  /// </summary>
  [TestCase("literalRows", 1, 1000.0)]
  [TestCase("helperRows", 1, 1002.0)]
  [TestCase("newRows", 1, 1000.0)]
  [TestCase("insideRows", 1, 4001.0)]
  [TestCase("copied", 1, 3001.0)]
  [TestCase("copiedFrom", 1, 3001.0)]
  [TestCase("flipped", 1, 3.0)]
  [TestCase("literalRows", 2, 2002.0)]
  [TestCase("helperRows", 2, 2003.0)]
  [TestCase("newRows", 2, 2002.0)]
  [TestCase("insideRows", 2, 5002.0)]
  [TestCase("copied", 2, 3002.0)]
  [TestCase("copiedFrom", 2, 3002.0)]
  [TestCase("flipped", 2, 33.0)]
  [TestCase("literalRows", 3, 3005.0)]
  [TestCase("helperRows", 3, 3004.0)]
  [TestCase("newRows", 3, 3004.0)]
  [TestCase("insideRows", 3, 6003.0)]
  [TestCase("copied", 3, 3003.0)]
  [TestCase("copiedFrom", 3, 3003.0)]
  [TestCase("flipped", 3, 23.0)]
  [TestCase("literalRows", 5, 5014.0)]
  [TestCase("helperRows", 5, 5006.0)]
  [TestCase("newRows", 5, 5008.0)]
  [TestCase("insideRows", 5, 8005.0)]
  [TestCase("copied", 5, 5009.0)]
  [TestCase("copiedFrom", 5, 5015.0)]
  [TestCase("flipped", 5, 43.0)]
  [TestCase("literalRows", 10, 10054.0)]
  [TestCase("helperRows", 10, 10011.0)]
  [TestCase("newRows", 10, 10018.0)]
  [TestCase("insideRows", 10, 13010.0)]
  [TestCase("copied", 10, 10024.0)]
  [TestCase("copiedFrom", 10, 10255.0)]
  [TestCase("flipped", 10, 113.0)]
  public void Writes_GiveWhatJavaScriptGives(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence classes and boundaries: rows a parameter holds and rows that are a parameter, left to the callers; a compound write
  /// proven by the length of its own row and a write measured by another row; rows pushed as a variable; a copy by <c>slice(0)</c>.
  /// </summary>
  [TestCase("param", 1, 33.0)]
  [TestCase("literalRow", 1, 313.0)]
  [TestCase("literalRow", 3, 513.0)]
  [TestCase("mismatched", 1, 32.0)]
  [TestCase("front", 1, 101.0)]
  [TestCase("front", 3, 303.0)]
  [TestCase("zero", 1, 25.0)]
  [TestCase("zero", 2, 35.0)]
  [TestCase("blocks", 1, 14.0)]
  [TestCase("blocks", 3, 16.0)]
  [TestCase("made", 1, 11.0)]
  [TestCase("made", 3, 13.0)]
  [TestCase("halves", 1, 0.5)]
  [TestCase("halves", 3, 1.5)]
  public void OtherRows_GiveWhatJavaScriptGives(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Boundary: rows a parameter holds, or that a parameter is, stay the arrays the callers give.</summary>
  [TestCase("addInto", "List<int[]> rows")]
  [TestCase("wrapped", "List<int[]>")]
  public void ParameterRows_AreNotDecidedHere(string function, string expected) {
    var at = _text.IndexOf($" {function}(", System.StringComparison.Ordinal);
    Assert.That(_text[_text.LastIndexOf('\n', at).._text.IndexOf("\n  }\n", at, System.StringComparison.Ordinal)], Does.Contain(expected));
  }

  /// <summary>
  /// Equivalence classes: rows and copies written past their length are lists, those written inside fixed arrays - rows a function
  /// of the file returns as a literal among them, while a method's rows are left to it - and rows of a helper's list of lists that a
  /// fraction is written into widen what the helper returns.
  /// </summary>
  [TestCase("literalRows", "List<global::System.Collections.Generic.List<double>>")]
  [TestCase("helperRows", "List<global::System.Collections.Generic.List<double>>")]
  [TestCase("newRows", "List<global::System.Collections.Generic.List<double>>")]
  [TestCase("insideRows", "List<double[]>")]
  [TestCase("expand", "List<byte> expand(")]
  [TestCase("expandFrom", "List<byte> expandFrom(")]
  [TestCase("flip", "byte[] flip(")]
  [TestCase("blocks", "List<double[]>")]
  [TestCase("made", "List<int[]>")]
  [TestCase("zeros", "List<global::System.Collections.Generic.List<double>> zeros(")]
  public void Arrays_AreListsWhereTheyGrow(string function, string expected) {
    var at = _text.IndexOf($" {function}(", System.StringComparison.Ordinal);
    var start = _text.LastIndexOf('\n', at);
    Assert.That(_text[start.._text.IndexOf("\n  }\n", at, System.StringComparison.Ordinal)], Does.Contain(expected));
  }

  /// <summary>Boundary: a write at the length of a row appends to it.</summary>
  [Test]
  public void WriteAtTheLength_Appends()
    => Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "hole", [1])), Is.EqualTo(2.0));

  /// <summary>Error path: a write past the length plus one, which leaves a hole, still traps.</summary>
  [Test]
  public void WriteLeavingAHole_Traps()
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, "hole", [3]), Throws.InstanceOf<IrTrapException>());
}
