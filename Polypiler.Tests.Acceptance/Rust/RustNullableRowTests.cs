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
      let r = h.run([k, 2, 3]);
      h.setKey([k & 255, 9]);
      r = (r * 13 + h.run(null)) | 0;
      r = (r * 13 + h.run([4, k])) | 0;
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

}
