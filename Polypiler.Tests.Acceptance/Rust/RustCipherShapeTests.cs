using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Shapes of the Cipher corpus built by <c>rustc</c> (#2563): a row of a field's list written while a method reads rows of the list
/// (stream/tsc-4.js), the length and a slice of a string constant whose helper is inlined (block/frog.js), a field's array handed
/// back from an object the function keeps to itself (ecc/parvaresh-vardy-code.js), a catch of every exception around code that
/// may panic (ecc/cortex-code.js), a variable given a value that borrows it (compression/huffman.js, block/darkcrypt-rijndael256.js), a new array a closure
/// writes (compression/snappy.js), and tables functions make, made on first use (compression/bcm.js). They give what the interpreter gives, which is node's.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustCipherShapeTests {

  private const string Source = """
    class L {
      constructor() { /** @type {uint8[][]} */ this.regs = [new Uint8Array([1, 0, 1, 1]), new Uint8Array([0, 1, 1, 0])]; }
      /** @param {number} k @returns {number} */
      feedback(k) { const reg = this.regs[k]; return reg[3] ^ reg[2]; }
      /** @param {number} k @returns {number} */
      clock(k) {
        const reg = this.regs[k];
        const fb = this.feedback(k);
        const out = reg[3];
        for (let i = 3; i > 0; i--) reg[i] = reg[i - 1];
        reg[0] = fb;
        return out;
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const l = new L(); let s = 0; for (let i = 0; i < n; ++i) s = s * 2 + l.clock(i & 1); return s; }
    const DIGITS = "0123456789";
    /** @param {number} i @returns {number} */
    export function g(i) { return parseInt(DIGITS.substring(i, i + 2), 10) + DIGITS.length; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task RowsReadByAMethod_AndAnInlinedStringConstant_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("shapes.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [5.0]), new("f", [12.0]), new("g", [1.0]), new("g", [7.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "22", "2918", "22", "88" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  private const string Found = """
    class Found {
      constructor() {
        /** @type {uint8[]} */
        this.best = null;
        /** @type {int32} */
        this.score = -1;
      }
    }
    class D {
      constructor() { /** @type {Found} */ this.last = null; }
      /** @param {uint8[]} data @param {Found} found */
      search(data, found) { if (data[0] > found.score) { found.best = data.slice(0, 2); found.score = data[0]; } }
      /** @param {uint8[]} data @returns {uint8[]} */
      decode(data) {
        const found = new Found();
        this.search(data, found);
        /** @type {uint8[]} */
        const best = found.best;
        const score = found.score;
        
        if (best === null || score < 0) throw new Error("none");
        return best;
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const r = new D().decode(new Uint8Array([n, 2, 3])); return r[0] * 10 + r[1]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AFieldsArrayHandedBackFromAnObjectTheFunctionKeeps_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("found.mjs", Found).Module!;
    PrototypeCall[] calls = [new("f", [5.0]), new("f", [9.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "52", "92" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  private const string Detect = """
    class C {
      /** @param {uint8[]} d @returns {uint8[]} */
      decode(d) { if (d[0] > 9) throw new Error("bad"); return d.slice(0, 2); }
      /** @param {uint8[]} d @returns {boolean} */
      detect(d) {
        try {
          const x = this.decode(d);
          for (let i = 0; i < x.length; ++i) { if (x[i] !== d[i]) return true; }
          return false;
        } catch (e) {
          return true;
        }
      }
      /** @param {uint8[]} d @returns {number} */
      count(d) {
        let r = 0;
        try {
          if (d.length === 1) return 7;
          const x = this.decode(d);
          r = x[1] + 1;
        } catch (e) {
          r = -1;
        }
        return r;
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const c = new C(); return (c.detect(new Uint8Array([n, 1, 2])) ? 1 : 0) + (c.detect(new Uint8Array([3, 4])) ? 10 : 0); }
    /** @param {number} n @returns {number} */
    export function g(n) { const c = new C(); return c.count(new Uint8Array([n, 4])) * 100 + c.count(new Uint8Array([n])); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ACatchOfEveryExceptionAroundCodeThatPanics_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("detect.mjs", Detect).Module!;
    PrototypeCall[] calls = [new("f", [5.0]), new("f", [12.0]), new("g", [3.0]), new("g", [12.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "0", "1", "507", "-93" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  private const string Walk = """
    class Node {
      /** @param {int32} value */
      constructor(value) {
        /** @type {int32} */
        this.value = value;
        /** @type {Node|null} */
        this.left = null;
      }
    }
    /** @param {int32} n @returns {int32} */
    export function depth(n) {
      const root = new Node(1);
      root.left = new Node(2);
      root.left.left = new Node(n);
      /** @type {Node|null} */
      let node = root;
      /** @type {int32} */
      let sum = 0;
      while (node !== null) {
        sum += node.value;
        node = node.left;
      }
      return sum;
    }
    /** @type {uint8[]} */
    const SBOX = [3, 1, 2, 0];
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {uint8[][]} */
      const w = new Array(4);
      for (let i = 0; i < 2; i++) {
        /** @type {uint8[]} */
        const word = [k & 3, (k + 1) & 3];
        w[i] = word;
      }
      for (let i = 2; i < 4; i++) {
        /** @type {uint8[]} */
        let temp = w[i - 1].slice();
        if (i % 2 === 0) {
          temp = [SBOX[temp[1]], SBOX[temp[0]]];
          temp[0] = temp[0] ^ 1;
        }
        w[i] = temp;
      }
      return w[3][0] + w[2][1];
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AVariableGivenAValueThatBorrowsIt_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("walk.mjs", Walk).Module!;
    PrototypeCall[] calls = [new("depth", [5]), new("depth", [-3]), new("run", [1]), new("run", [6])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "8", "0", "4", "3" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  private const string Copied = """
    class Q {
      constructor() {
        /** @type {uint8[]} */
        this.buf = [];
      }
      /** @param {uint8} b */
      feed(b) { this.buf.push(b); }
      /** @param {uint8[]} input @returns {int32} */
      sum(input) { let s = 0; for (let i = 0; i < input.length; i++) s += input[i]; return s; }
      /** @returns {int32} */
      result() { return this.sum(new Uint8Array(this.buf)); }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const q = new Q(); q.feed(k & 255); q.feed(7); return q.result(); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ANewArrayAClosureWrites_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("copy.mjs", Copied).Module!;
    PrototypeCall[] calls = [new("run", [3]), new("run", [300])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "10", "51" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  private const string Tables = """
    /** @param {float64} x @param {float64[]} low @returns {float64} */
    function split(x, low) { low[0] = x - Math.floor(x); return Math.floor(x); }
    /** @returns {int16[]} */
    function buildSquash() {
      /** @type {int16[]} */
      const table = new Int16Array(8);
      for (let i = 0; i < 8; ++i) {
        /** @type {float64[]} */
        const low = new Float64Array(1);
        const p = 1.0 / (1.0 + Math.exp(-(i - 4) / 2.0));
        table[i] = split(p * 4096.0, low) + (low[0] > 0.5 ? 1 : 0);
      }
      return table;
    }
    /** @param {int16[]} squash @returns {int16[]} */
    function buildStretch(squash) {
      /** @type {int16[]} */
      const table = new Int16Array(8);
      for (let i = 0; i < 8; ++i) table[i] = squash[7 - i] + 1;
      return table;
    }
    /** @type {int16[]} */
    const SQUASH = buildSquash();
    /** @type {int16[]} */
    const STRETCH = buildStretch(SQUASH);
    /** @param {int32} k @returns {int32} */
    export function run(k) { return SQUASH[k & 7] + STRETCH[(k + 1) & 7]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task TablesMadeOnFirstUse_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("tables.mjs", Tables).Module!;
    PrototypeCall[] calls = [new("run", [0]), new("run", [3]), new("run", [6])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "3483", "3093", "3483" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
