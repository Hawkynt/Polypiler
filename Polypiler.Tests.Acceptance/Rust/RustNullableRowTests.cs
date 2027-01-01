using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Arrays that may be null handed back or lent, and rows of shared lists written in place, in Rust (#2551), built by
/// <c>rustc</c>: they give what the interpreter gives, and what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustNullableRowTests {

  private const string Shapes = """
    class Holder {
      constructor() {
        /** @type {uint8[]} */
        this._key = null;
        /** @type {uint8[]} */
        this.kept = null;
      }
      /** @param {uint8[]} value */
      setKey(value) { this._key = [...value]; }
      get key() { return this._key ? [...this._key] : null; }
      /** @param {uint8[]} data @returns {uint8[]} */
      unfold(data) { return data; }
      /** @param {uint8[]} k @param {uint8[]} d @returns {int32} */
      sum(k, d) {
        let s = 0;
        if (k) for (let i = 0; i < k.length; i++) s = s * 31 + k[i];
        if (d) for (let i = 0; i < d.length; i++) s = (s * 7 + d[i]) | 0;
        return s;
      }
      /** @param {uint8[]} data @returns {int32} */
      run(data) {
        this.kept = this.unfold(data);
        return this.sum(this.key, this.kept);
      }
    }
    /** @param {int32} w @param {uint8[]} row */
    function spread(w, row) { for (let i = 0; i < row.length; i++) row[i] = (w >>> (i * 8)) & 255; }
    /** @param {uint8[]} row @returns {int32} */
    function pack(row) { let w = 0; for (let i = 0; i < row.length; i++) w |= row[i] << (i * 8); return w; }
    /** @param {uint8[][]} s */
    function mix(s) {
      for (let i = 0; i < s.length; i++) spread(pack(s[i]) ^ 0x01020304, s[i]);
    }
    class Box {
      constructor() {
        /** @type {uint8[][]} */
        this.rows = [];
      }
      /** @param {int32} n */
      build(n) {
        for (let i = 0; i < n; i++) this.rows.push([i, i + 1, i + 2, i + 3]);
        mix(this.rows);
      }
    }
    /** @param {int32} n @returns {int32} */
    function nested(n) {
      /** @type {int32[][]} */
      const a = new Array(n);
      /** @type {int32[][]} */
      const b = new Array(n);
      for (let i = 0; i < n; i++) { a[i] = [0, 0]; b[i] = [0, 0]; }
      /** @type {int32[][][]} */
      const ek = [a, b];
      const which = 1;
      for (let i = 0; i < n; i++) { ek[which][i][0] = i * 3; ek[0][i][1] = i + 5; }
      let r = 0;
      for (let i = 0; i < n; i++) r = r * 11 + ek[0][i][1] + ek[1][i][0];
      return r;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const h = new Holder();
      let r = h.run([k & 255, 2, 3]);
      h.setKey([k & 255, 9]);
      r = (r * 13 + h.run(null)) | 0;
      r = (r * 13 + h.run([4, k & 255])) | 0;
      const box = new Box();
      box.build(k % 4 + 2);
      for (let i = 0; i < box.rows.length; i++) r = (r * 17 + pack(box.rows[i])) | 0;
      return (r * 19 + nested(k % 5 + 1)) | 0;
    }
    """;

  [Test]
  public async Task NullableArraysAndSharedRows_RunAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("rows.mjs", Shapes).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [6])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "-823749302", "480491283" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  private const string Accessor = """
    class Coder {
      constructor() {
        /** @type {int32} */
        this.mask = 3;
        /** @type {int32[][]} */
        this.rows = [];
        for (let i = 0; i < 4; ++i) this.rows.push([1024, 1024, 1024, 1024]);
      }
      /** @param {int32} at @returns {int32[]} */
      pick(at) {
        const index = (at & this.mask) ^ 1;
        return this.rows[index];
      }
    }
    class Encoder {
      constructor() {
        /** @type {int32} */
        this.low = 7;
      }
      /** @param {int32[]} probs @param {int32} i @param {int32} bit */
      bump(probs, i, bit) { probs[i] = (probs[i] + (bit ? 31 : -17)) | 0; this.low = (this.low * 3 + probs[i]) | 0; }
      /** @param {int32[]} probs @param {int32} i @returns {int32} */
      take(probs, i) { probs[i] = probs[i] >> 1; return probs[i] & 1; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const c = new Coder();
      const e = new Encoder();
      let s = 0;
      for (let n = 0; n < 12; ++n) {
        const probs = c.pick(n + k);
        e.bump(probs, n & 3, n & 1);
        s = (s << 1) + e.take(probs, (n + 1) & 3);
      }
      let t = 0;
      for (let i = 0; i < 4; ++i) for (let j = 0; j < 4; ++j) t = (t * 5 + c.rows[i][j]) | 0;
      return (t * 13 + s + e.low) | 0;
    }
    """;

  [Test]
  public async Task ARowAMethodPicks_RunsAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("accessor.mjs", Accessor).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [6])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "1540047651", "-1220086109" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  /// <summary>An array that may be null and is made in place, handed to a virtual method that gives no array back (#2563).</summary>
  private const string Setter = """
    class Base {
      constructor() { /** @type {int32} */ this.n = 0; }
      /** @param {Uint8Array|null} k */
      setKey(k) { this.n = 1; }
      /** @returns {Uint8Array|null} */
      key() { return this.n > 1 ? new Uint8Array([1, 2]) : null; }
    }
    class Gcm extends Base {
      /** @param {Uint8Array|null} k */
      setKey(k) { this.n = k === null ? 0 : k.length; }
    }
    /** @param {int32} n @returns {int32} */
    export function run(n) {
      /** @type {Base} */
      let b = new Base();
      if (n > 0) b = new Gcm();
      b.n = n;
      b.setKey(b.key());
      return b.n;
    }
    """;

  [Test]
  public async Task AMadeArrayThatMayBeNull_GivenToAVirtualMethod_RunsAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("setter.mjs", Setter).Module!;
    PrototypeCall[] calls = [new("run", [0]), new("run", [1]), new("run", [3])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "1", "0", "2" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
