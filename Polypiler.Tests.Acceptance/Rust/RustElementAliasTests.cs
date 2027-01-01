using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Rows of lists of arrays written in place in Rust (#2484), built by <c>rustc</c>: a store into a row of a list a
/// variable, a field and the module hold, a step of a row named by an element of the data, and an array given to a field
/// and written afterwards. They give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustElementAliasTests {

  private const string Source = """
    const SB = [new Uint8Array(4), new Uint8Array(4)];
    class P {
      constructor() { /** @type {uint8[][]} */ this.b = [new Uint8Array(4), new Uint8Array(4)]; /** @type {number} */ this.k = 1; }
      /** @param {number} v @returns {number} */
      g(v) { this.b[this.k][2] = v; SB[1][3] = v; return this.b[1][2] + SB[1][3]; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; t[1][2] = n; const p = new P(); const q = p; q.g(n); return t[1][2] + p.g(n + 1); }
    /** @param {number} n @returns {number} */
    export function h(n) {
      /** @type {int32[][]} */ const counts = [];
      for (let i = 0; i < 4; ++i) counts.push(new Int32Array(4));
      /** @type {uint8[]} */ const d = [1, 2, 1, 3, 1, n & 3];
      for (let i = 1; i < d.length; ++i) { /** @type {int32[]} */ const row = counts[d[i - 1]]; ++row[d[i]]; }
      return counts[1][2] * 10 + counts[2][1];
    }
    /** @param {number} n @returns {number} */
    export function k(n) {
      /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)];
      const d = new Int32Array([1, 0, 1]);
      for (let i = 0; i < d.length; ++i) { const row = t[d[i]]; row[i] = n + i; }
      return t[1][0] + t[1][2] + t[0][1];
    }
    class H {
      constructor() { /** @type {uint8[]|null} */ this.lr = null; }
      /** @param {number} n @returns {number} */
      init(n) { /** @type {uint8[]} */ const lr = new Array(4); this.lr = lr; for (let i = 0; i < 4; i++) lr[i] = n + i; return this.lr[3]; }
      /** @param {number} n @returns {number} */
      swap(n) { /** @type {uint8[]} */ const lr = new Array(4); this.lr = lr; this.lr = new Array(4); lr[0] = n; return lr[0] + this.lr[0]; }
    }
    /** @param {number} n @returns {number} */
    export function g(n) { const h = new H(); const o = h; return o.init(n) + h.lr[1]; }
    /** @param {number} n @returns {number} */
    export function s(n) { const h = new H(); const o = h; return o.swap(n) + h.lr.length; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task RowsOfListsOfArrays_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("rows.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [5.0]), new("f", [300.0]), new("h", [2.0]), new("h", [1.0]), new("k", [5.0]), new("g", [5.0]), new("s", [5.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "17", "134", "21", "11", "18", "14", "9" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>A row of a local list written while the list is given to methods that only read it (#2563).</summary>
  private const string Reader = """
    class C {
      /** @param {uint32[][]} t @param {number} i @returns {number} */
      deep(t, i) { return t.length + t[i][1]; }
      /** @param {uint32[][]} t @param {uint32[]} lr */
      mix(t, lr) { lr[0] = (lr[0] + t[0][0] + this.deep(t, 1)) >>> 0; }
      /** @param {number} n @returns {number} */
      run(n) {
        /** @type {uint32[][]} */
        const t = [new Uint32Array([n, 2]), new Uint32Array([3, 4])];
        /** @type {uint32[]} */
        const lr = new Uint32Array(2);
        for (let s = 0; s < 2; s++) {
          const row = t[s];
          for (let j = 0; j < 2; j++) {
            this.mix(t, lr);
            row[j] = lr[0];
          }
        }
        return t[0][0] + t[1][1];
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { return new C().run(n); }
    """;

  [Test]
  public async Task ARowOfAListGivenToAReader_RunsAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("reader.mjs", Reader).Module!;
    PrototypeCall[] calls = [new("f", [1.0]), new("f", [7.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "53", "83" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  /// <summary>Two rows of a list swapped through a variable (#2563).</summary>
  private const string Swap = """
    /** @param {number} n @returns {number} */
    export function f(n) {
      /** @type {uint8[][]} */
      const rows = [];
      for (let i = 0; i < 3; ++i) rows[i] = [i, n];
      for (let col = 0; col < 2; ++col) {
        const pivot = col + 1;
        if (pivot !== col) {
          const temp = rows[col];
          rows[col] = rows[pivot];
          rows[pivot] = temp;
        }
      }
      return rows[0][0] * 100 + rows[1][0] * 10 + rows[2][0];
    }
    """;

  [Test]
  public async Task ARowSwappedThroughAVariable_RunsAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("swap.mjs", Swap).Module!;
    PrototypeCall[] calls = [new("f", [5.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "120" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  /// <summary>Rows of a list a list of holes holds, written in place with calls of the module around them (block/unicorn-a.js, #2852).</summary>
  private const string Nested = """
    const OpCodes = {
      /** @param {int32} a @param {int32} b @returns {int32} */
      Xor32(a, b) { return (a ^ b) >>> 0; },
      /** @param {uint8} v @param {int32} n @returns {uint8} */
      RotL8(v, n) { return ((v << n) | (v >>> (8 - n))) & 0xFF; },
      /** @param {int32} a @param {int32} b @returns {int32} */
      And32(a, b) { return (a & b) >>> 0; }
    };
    /** @param {uint8[]} key @returns {uint8[][][]} */
    function expand(key) {
      /** @type {uint8[][][]} */
      const roundKeys = new Array(4);
      for (let round = 0; round < 4; round++) {
        /** @type {uint8[][]} */
        const pair = [new Uint8Array(2), new Uint8Array(2)];
        roundKeys[round] = pair;
        for (let i = 0; i < 2; i++) {
          roundKeys[round][0][i] = key[(round * 2 + i) % key.length];
          roundKeys[round][0][i] = OpCodes.Xor32(roundKeys[round][0][i], OpCodes.RotL8(key[(round + i) % key.length], OpCodes.And32(round, 7)));
          roundKeys[round][1][i] = OpCodes.Xor32(roundKeys[round][1][i], OpCodes.And32(round * 17 + i * 11, 0xFF));
        }
      }
      return roundKeys;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const r = expand([k, 2, 3, 4, 5]);
      let s = 0;
      for (let a = 0; a < 4; a++) s = s * 3 + r[a][0][1] + r[a][1][0];
      return s;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task RowsOfAListAListHolds_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("nested.mjs", Nested).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [200])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>Rows of lists in a list beside what only reads them, puts new arrays in their place or adds to a list by another name (#2852).</summary>
  private const string Beside = """
    /** @param {uint8[]} a @returns {int32} */
    function sum(a) { let s = 0; for (let i = 0; i < a.length; i++) s += a[i]; return s; }
    /** @param {uint8[][]} p */
    function poke(p) { p[0][0] = 9; }
    /** @returns {uint8[][][]} */
    function pairs() { return [[new Uint8Array(2), new Uint8Array(2)], [new Uint8Array(2), new Uint8Array(2)]]; }
    /** @param {int32} m @returns {int32} */
    export function read(m) { const k = pairs(); k[0][0][0] = m; const a = k[0][0]; let t = a[0] + a.length; for (const r of k[0]) t += r[0] + sum(r); return t * 100 + sum(k[0][0]); }
    /** @param {int32} m @returns {int32} */
    export function put(m) {
      const k = pairs(); let t = 0;
      for (let i = 0; i < 2; i++) { const a = new Uint8Array(2); a[1] = m; k[i][0] = a; k[i][0][0] = i + 1; t = t * 10 + k[i][0][0] + k[i][0][1]; }
      k[1][0] = k[0][0].slice(); k[0][0][0] = 7; return t * 100 + k[1][0][0] * 10 + k[0][0][0];
    }
    /** @param {int32} m @returns {int32} */
    export function shared(m) { const k = pairs(); k[1] = k[0]; k[0][0][0] = m; k[1][0][0] += 1; poke(k[1]); return k[0][0][0] * 10 + k[1][0][1]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task RowsOfAListAListHolds_BesideTheirReads_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("beside.mjs", Beside).Module!;
    PrototypeCall[] calls = [new("read", [1]), new("read", [200]), new("put", [3]), new("shared", [4])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>An array added to a list by another name of it stands in the list for the reads that follow (#2852).</summary>
  [Test]
  public async Task AnArrayAddedToAListAnotherListHolds_IsThereForTheNextRead() {
    var module = JavaScriptFrontend.Import("added.mjs", """
      /** @param {int32} m @returns {int32} */
      export function added(m) {
        /** @type {uint8[][][]} */ const k = [[new Uint8Array(2)], [new Uint8Array(2)]];
        const a = new Uint8Array(2); a[0] = m; k[0].push(a);
        const c = k[0][1][0]; return a[0] * 10 + c + k[0].length;
      }
      """).Module!;
    PrototypeCall[] calls = [new("added", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
