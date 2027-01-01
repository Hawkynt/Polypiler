using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Variables of fields' arrays and arrays on two paths in Rust (#2516, #2517), built by <c>rustc</c>: a field stored
/// twice in one statement, an object given another before its field is named, a plain struct's field a call reads in
/// an index, a field's array given to a variable after a new one, new arrays returned on two paths. They give what
/// the interpreter gives, and what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldArrayPathTests {

  private const string Reborrows = """
    class F {
      constructor() { /** @type {int32[]} */ this.counts = new Int32Array(4); /** @type {int32[]} */ this.n = new Int32Array(8); }
      /** @param {int32} c @param {int32} v */
      twice(c, v) { this.n[c] = this.n[c + 4] = v; }
    }
    class H {
      constructor() { /** @type {int32[]} */ this.prev = new Int32Array(8); }
      /** @param {int32} p @returns {int32} */
      at(p) { return p & (this.prev.length - 1); }
      /** @param {int32} p @returns {int32} */
      chain(p) { this.prev[this.at(p)] = p; return this.prev[this.at(p + 9)]; }
    }
    /** @param {F} a @param {F} b @param {int32} k @returns {int32} */
    function bump(a, b, k) {
      let f = a;
      if (k > 2) f = b;
      f.counts[k & 3] = f.counts[k & 3] + 1;
      return f.counts[k & 3];
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const a = new F(); const b = new F(); const h = new H();
      let r = 0;
      for (let i = 0; i < k; ++i) { r = r * 3 + bump(a, b, i) + h.chain(i); a.twice(i & 3, i + 1); }
      return r + a.n[0] + a.n[5] * 7 + b.counts[3] * 11;
    }
    """;

  private const string Paths = """
    class S {
      constructor() { /** @type {int32[]} */ this.a = []; }
      /** @param {int32} n */
      set(n) { this.a = make(n); }
      /** @returns {int32} */
      sum() {
        /** @type {int32[]} */
        let ad = [];
        if (this.a) ad = this.a;
        let s = 0;
        for (let i = 0; i < ad.length; ++i) s += ad[i];
        return s;
      }
    }
    /** @param {int32} n @returns {int32[]} */
    function make(n) {
      if (n <= 0) {
        /** @type {int32[]} */
        const empty = [];
        return empty;
      }
      /** @type {int32[]} */
      const out = new Array(n);
      for (let i = 0; i < n; ++i) out[i] = i * n + 1;
      return out;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const s = new S();
      let r = s.sum();
      for (let i = -1; i < k; ++i) { s.set(i); r = r * 5 + s.sum() + make(i).length; }
      return r;
    }
    """;

  [TestCase(Reborrows, "1151", "266012")]
  [TestCase(Paths, "16", "2595")]
  public async Task FieldArraysAndPaths_RunAsTheInterpreterDoes(string source, string first, string second) {
    var module = JavaScriptFrontend.Import("paths.mjs", source).Module!;
    PrototypeCall[] calls = source == Paths ? [new("run", [3]), new("run", [6])] : [new("run", [7]), new("run", [12])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { first, second }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
