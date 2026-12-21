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

}
