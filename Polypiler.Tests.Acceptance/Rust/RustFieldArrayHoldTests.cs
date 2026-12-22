using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Fields' arrays and parts of values a variable names, in Rust (#2549), built by <c>rustc</c>: a cell's guard dropped
/// after its last use, also where an object copies its own field, a field's array taken out of the field given
/// another, a variable given two fields, a row read at the position of its declaration, copies of parts written, a
/// string bound for a second read and the same field of two plain structs. They give what the interpreter gives, and
/// what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldArrayHoldTests {

  private const string Shapes = """
    class Table {
      constructor() {
        /** @type {int32[]} */
        this.keys = new Int32Array(4).fill(-1);
        /** @type {int32[]} */
        this.items = [1, 2, 3];
        /** @type {int32} */
        this.mask = 3;
      }
      /** @param {Table} other */
      copyFrom(other) {
        this.items = other.items.slice();
      }
      grow() {
        /** @type {int32[]} */
        const old = this.keys;
        /** @type {int32} */
        const size = (this.mask + 1) * 2;
        this.keys = new Int32Array(size).fill(-1);
        this.mask = size - 1;
        for (let i = 0; i < old.length; i++) {
          if (old[i] !== -1) this.keys[old[i] & this.mask] = old[i];
        }
      }
      /** @param {int32} k */
      put(k) {
        this.keys[k & this.mask] = k;
      }
    }
    class Once {
      constructor() {
        /** @type {int32[]} */
        this.result = null;
        /** @type {int32[]} */
        this.first = new Int32Array([7]);
        /** @type {int32[]} */
        this.second = new Int32Array([9, 4]);
      }
      /** @param {int32} n */
      feed(n) { this.result = new Int32Array([n, n + 1]); }
      /** @returns {int32[]} */
      take() {
        if (!this.result) throw new Error("no result");
        /** @type {int32[]} */
        const output = this.result;
        this.result = null;
        return output;
      }
      /** @param {boolean} wide @returns {int32} */
      pick(wide) {
        /** @type {int32[]} */
        let chosen = this.first;
        if (wide) chosen = this.second;
        return sum(chosen);
      }
    }
    class State {
      constructor() {
        /** @type {int32[]} */
        this.v = new Int32Array([1, 2, 3]);
      }
      /** @param {State} other */
      copyFrom(other) {
        /** @type {int32[]} */
        const source = other.v;
        /** @type {int32[]} */
        const copy = new Int32Array(source.length);
        for (let i = 0; i < source.length; i++) copy[i] = source[i] * 2;
        this.v = copy;
      }
    }
    class Rows {
      constructor() {
        /** @type {int32[][]} */
        this.rows = [new Int32Array([1, 2]), new Int32Array([3, 4]), new Int32Array([5, 6]), new Int32Array([7, 8])];
        /** @type {int32} */
        this.at = 0;
      }
      step() {
        /** @type {int32[]} */
        const ahead = this.rows[(this.at + 1) & 3];
        this.at = (this.at + 1) & 3;
        /** @type {int32[]} */
        const here = this.rows[this.at];
        ahead[0] = ahead[0] + here[1];
      }
    }
    class Pair {
      /** @param {int32[]} a @param {int32[]} b */
      constructor(a, b) { this.a = a; this.b = b; }
    }
    /** @param {int32[]} x @returns {Pair} */
    function split(x) { return new Pair([x[0] + 1, x[1]], [x[1] * 2, x[0]]); }
    /** @param {int32[]} values @returns {int32} */
    function sum(values) { let s = 0; for (let i = 0; i < values.length; i++) s += values[i]; return s; }
    /** @param {int32} rounds @returns {int32} */
    function permute(rounds) {
      /** @type {int32[]} */
      let x = [1, 2];
      /** @type {int32[]} */
      let y = [3, 4];
      for (let r = 0; r < rounds; r++) {
        x[0] = x[0] ^ r;
        const out = split(x);
        x = out.a;
        const b = out.b;
        y[0] = (y[0] + b[0]) | 0;
        y[1] = (y[1] + y[0]) | 0;
      }
      return sum(x) * 7 + sum(y);
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const t = new Table();
      for (let i = 0; i < k; i++) { t.put(i * 3); if (i === 2) t.grow(); }
      const u = new Table();
      u.items = [k, (k + 1) | 0];
      t.copyFrom(u);
      u.items[0] = 100;
      const o = new Once();
      o.feed(k);
      const got = o.take();
      const s1 = new State();
      const s2 = new State();
      const keep = [s1, s2];
      s2.v[1] = k;
      keep[0].copyFrom(keep[1]);
      s1.copyFrom(s1);
      const rows = new Rows();
      for (let i = 0; i < k; i++) rows.step();
      return sum(t.keys) + sum(t.items) * 3 + sum(got) * 5 + o.pick(k > 2) * 11 + rows.rows[1][0] * 13 + rows.rows[2][0] * 17 + permute(k) * 19 + sum(s1.v) * 23;
    }
    """;

  private const string Strings = """
    /** @param {int32} n @returns {string} */
    function seq(n) { let s = ""; for (let i = 0; i < n; i++) s += String.fromCharCode(97 + i); return s; }
    /** @param {string} hex @returns {int32[]} */
    function bytes(hex) { const out = []; for (let i = 0; i < hex.length; i++) out.push(hex.charCodeAt(i)); return out; }
    class Case {
      /** @param {string} name @param {int32[]} input */
      constructor(name, input) { this.name = name; this.input = input; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const cases = [new Case("z", []), new Case("a", bytes(seq(3))), new Case("b", bytes(seq(k))), new Case("c", bytes(seq(3)))];
      let r = 0;
      for (const c of cases) r = r * 31 + c.input.length + (c.input.length > 0 ? c.input[0] : 0);
      return r;
    }
    """;

  private const string Plain = """
    class Out {
      /** @param {int32[]} a @param {int32[]} b */
      constructor(a, b) { this.a = a; this.b = b; }
    }
    /** @param {int32[]} x @returns {Out} */
    function sbox(x) { return new Out([x[0] ^ 5, x[1]], [x[1] + 1, x[0]]); }
    /** @param {int32[]} p @param {int32[]} q @returns {int32} */
    function mix(p, q) { return p[0] * 3 + q[1]; }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      let x = [k, 1];
      /** @type {int32[]} */
      let y = [2, k];
      let r = 0;
      for (let i = 0; i < 3; i++) {
        const o1 = sbox(x);
        const b1 = o1.b;
        const o2 = sbox(y);
        const b2 = o2.b;
        r = r * 7 + mix(b1, b2);
        x = [b1[0], b2[0]];
        y = [b2[1], b1[1]];
      }
      return r;
    }
    """;

  [TestCase(Shapes, 5, 1, "3886", "1608")]
  [TestCase(Strings, 3, 5, "99300", "99362")]
  [TestCase(Plain, 3, 9, "528", "672")]
  public async Task FieldArraysAndParts_RunAsTheInterpreterDoes(string source, int first, int second, string firstResult, string secondResult) {
    var module = JavaScriptFrontend.Import("holds.mjs", source).Module!;
    PrototypeCall[] calls = [new("run", [first]), new("run", [second])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { firstResult, secondResult }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  /// <summary>A field stepped as a value beside a variable that names another field's array, a local stepped in a closure (#2563).</summary>
  private const string Feeder = """
    class H {
      constructor() { /** @type {uint8[]} */ this.buffer = new Uint8Array(4); /** @type {int32} */ this.pos = 0; /** @type {int32} */ this.sum = 0; }
      _absorb() { for (let i = 0; i < 4; i++) this.sum = (this.sum + this.buffer[i]) | 0; }
      /** @param {uint8[]} data */
      feed(data) {
        /** @type {int32} */
        let offset = 0;
        while (offset < data.length && this.pos < 4) {
          this.buffer[this.pos++] = data[offset++];
        }
        while (this.pos === 4) {
          this._absorb();
          this.pos = 0;
          while (offset < data.length && this.pos < 4) {
            this.buffer[this.pos++] = data[offset++];
          }
        }
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const h = new H(); h.feed(new Uint8Array([n, 2, 3, 4, 5, 6, 7, 8, 9])); return h.sum; }
    """;

  /// <summary>A field's array saved, the field given a copy of it and put back (#2563).</summary>
  private const string Snapshot = """
    class S {
      constructor() { /** @type {uint32[]} */ this.a = new Uint32Array([1, 2]); /** @type {uint32[]} */ this.b = new Uint32Array([3, 4]); }
      mix() { this.a[0] = (this.a[0] + this.b[1]) >>> 0; this.b[0] = (this.b[0] ^ this.a[1]) >>> 0; }
      /** @returns {number} */
      finalize() {
        const savedA = this.a;
        const savedB = this.b;
        this.a = this.a.slice();
        this.b = this.b.slice();
        this.mix();
        const r = this.a[0] + this.b[0];
        this.a = savedA;
        this.b = savedB;
        return r;
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const s = new S(); s.a[1] = n; return s.finalize() + s.finalize() + s.a[0]; }
    """;

  [TestCase(Feeder, 1, 200, "36", "235")]
  [TestCase(Snapshot, 5, 9, "23", "31")]
  public async Task SteppedFieldsAndSnapshots_RunAsTheInterpreterDoes(string source, int first, int second, string firstResult, string secondResult) {
    var module = JavaScriptFrontend.Import("steps.mjs", source).Module!;
    PrototypeCall[] calls = [new("f", [(double)first]), new("f", [(double)second])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { firstResult, secondResult }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
