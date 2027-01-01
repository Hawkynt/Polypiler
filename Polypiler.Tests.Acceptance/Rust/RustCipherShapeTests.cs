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
/// writes (compression/snappy.js), tables functions make, made on first use (compression/bcm.js), a list a spread binds (block/tea.js), two
/// collections rotated through a third (compression/tunstall.js), a list reversed in place (compression/ans.js), a catch around a loop's step that breaks the loop (compression/golomb-bitstream.js), the bounds check of a read of a field's array (block/xtea.js) a
/// BigInt global made from another (asymmetric/x25519.js) and lists copied once filled (compression/zstd.js). They give what the interpreter gives, which is node's.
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

  private const string Gap = """
    const Ops = {
      /** @param {string} h @returns {uint8[]} */
      Hex(h) { /** @type {uint8[]} */ const r = []; for (let i = 0; i < h.length; i += 2) r.push(parseInt(h.substr(i, 2), 16)); return r; },
      /** @param {uint8} a @param {uint8} b @param {uint8} c @param {uint8} d @returns {uint32} */
      Pack(a, b, c, d) { return ((a << 24) | (b << 16) | (c << 8) | d) >>> 0; }
    };
    class T {
      constructor() {
        /** @type {uint32} */
        this.delta = Ops.Pack(...Ops.Hex("9E3779B9"));
      }
    }
    /** @param {int32} k @returns {number} */
    export function spread(k) { const t = new T(); return (t.delta ^ k) >>> 0; }
    class E {
      /** @param {int32} v */
      constructor(v) { /** @type {int32} */ this.v = v; }
    }
    /** @param {E[]} entries */
    function reverseTwice(entries) {
      const n = entries.length;
      /** @type {E[]} */
      let src = entries.slice();
      /** @type {E[]} */
      let dst = new Array(n);
      for (let width = 1; width < n; width *= 2) {
        for (let k = 0; k < n; k++) dst[k] = src[n - 1 - k];
        /** @type {E[]} */
        const swap = src;
        src = dst;
        dst = swap;
      }
      for (let i = 0; i < n; i++) entries[i] = src[i];
    }
    /** @param {int32} k @returns {int32} */
    export function rotate(k) {
      const e = [new E(k), new E(3), new E(9)];
      reverseTwice(e);
      return e[0].v * 100 + e[1].v * 10 + e[2].v;
    }
    class X {
      constructor() {
        /** @type {uint32[]} */
        this.words = [1, 2, 3, 4];
        /** @type {uint32[]} */
        this.sums = [];
      }
      /** @param {int32} k */
      setup(k) {
        this.words = [k >>> 0, (k + 1) >>> 0, (k + 2) >>> 0, (k + 3) >>> 0];
        this.sums = new Array(8);
        /** @type {uint32} */
        let j = 0;
        for (let i = 0; i < 8; i++) {
          this.sums[i] = (j + this.words[j & 3]) >>> 0;
          j = (j + 7) >>> 0;
          this.sums[i] = (this.sums[i] + this.words[(j >>> 1) & 3]) >>> 0;
        }
      }
    }
    /** @param {int32} k @returns {number} */
    export function words(k) { const x = new X(); x.setup(k); return x.sums[7]; }
    /** @param {int32} k @returns {int32} */
    export function reversed(k) {
      /** @type {int32[]} */
      const tail = [];
      tail.push(k);
      tail.push(2);
      tail.push(3);
      tail.reverse();
      let s = 0;
      for (let i = 0; i < tail.length; i++) s = s * 10 + tail[i];
      return s;
    }
    /** @param {int32} k @returns {int32} */
    export function stepped(k) {
      /** @type {int32[]} */
      const a = [1, 2, 3, 4];
      let s = 0;
      for (let i = 0; i < 8; i++) {
        try {
          if (a[i] > k) break;
          if (a[i] === 2) continue;
          s += a[i];
        } catch (e) {
          break;
        }
      }
      return s;
    }
    /** @param {int32} k @returns {int32} */
    export function outer(k) {
      /** @type {int32[]} */
      const a = [1, 2, 3, 4];
      let s = 0;
      around: for (let j = 0; j < 2; j++) {
        for (let i = 0; i < 6; i++) {
          try {
            if (a[i] > k) break around;
            s += a[i];
          } catch (e) {
            s = -1;
          }
        }
      }
      return s;
    }
    /** @type {BigInt} */
    let P = (1n << 255n) - 19n;
    const P_MINUS_2 = P - 2n;
    /** @param {int32} k @returns {number} */
    export function fixed(k) { return Number((P_MINUS_2 + BigInt(k)) % 1000n); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task TheCipherGapShapes_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("gap.mjs", Gap).Module!;
    PrototypeCall[] calls = [new("spread", [0]), new("spread", [5]), new("rotate", [1]), new("rotate", [7]), new("words", [2]), new("words", [100]), new("fixed", [0]), new("fixed", [9]), new("reversed", [1]), new("reversed", [7]), new("stepped", [10]), new("stepped", [2]), new("outer", [10]), new("outer", [2])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "2654435769", "2654435772", "139", "739", "54", "250", "947", "956", "321", "327", "8", "1", "-1", "3" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>
  /// Cells a call's arguments read while the call writes them (#2749): an element of a list handed to the call as well
  /// (block/threefish.js), an element of a field the call replaces (classical/solitaire.js), one field given as the array a call
  /// reads and the one it writes (mac/pelican.js) and a variable of a field's array inside a block (stream/darkcrypt-dicing.js).
  /// </summary>
  private const string Cells = """
    /** @param {uint32[]} w @param {int32} i @param {uint32} b */
    function addTo(w, i, b) { w[i] = (w[i] + b) >>> 0; }
    /** @param {uint32[]} w @param {int32} i @param {uint32} b @returns {uint32} */
    function peek(w, i, b) { return (w[i] + b) >>> 0; }
    /** @param {int32} k @returns {uint32} */
    export function added(k) {
      /** @type {uint32[]} */
      const x = [1, 2, 3, 4];
      for (let n = 0; n < k; n++) addTo(x, n & 3, x[(n + 1) & 3]);
      return x[0] + x[1] + x[2] + x[3];
    }
    /** @param {int32} k @returns {uint32} */
    export function peeked(k) {
      /** @type {uint32[]} */
      const x = [1, 2, 3, 4];
      let s = 0;
      for (let n = 0; n < k; n++) s = (s + peek(x, n & 3, x[(n + 1) & 3])) >>> 0;
      return s;
    }
    class D {
      constructor() { /** @type {uint32[]} */ this.deck = [5, 6, 7]; }
      /** @param {uint32} c @returns {uint32} */
      value(c) { return c + 1; }
      /** @param {uint32} n */
      cut(n) { /** @type {uint32[]} */ const r = []; for (let i = 0; i < this.deck.length; i++) r.push(this.deck[i] + n); this.deck = r; }
      step() { this.cut(this.value(this.deck[this.deck.length - 1])); }
    }
    /** @param {int32} k @returns {uint32} */
    export function cut(k) { const d = new D(); for (let i = 0; i < k; i++) d.step(); return d.deck[0]; }
    class P {
      constructor() { /** @type {uint8[]} */ this.state = [1, 2, 3, 4]; }
      /** @param {uint8[]} input @param {uint8[]} output */
      enc(input, output) { for (let i = 0; i < 4; i++) output[i] = (input[3 - i] + 1) & 0xFF; }
      init() { this.enc(this.state, this.state); }
    }
    /** @param {int32} k @returns {int32} */
    export function inPlace(k) { const p = new P(); for (let i = 0; i < k; i++) p.init(); return p.state[0] * 1000 + p.state[3]; }
    class K {
      constructor() { /** @type {uint32[]} */ this.a = [1, 2]; /** @type {uint32[]} */ this.b = [3, 4]; }
      turn() {
        {
          /** @type {uint32[]} */
          const c = this.a;
          const t = c[0];
          c[0] = c[1]; c[1] = t;
        }
        for (let i = 0; i < 2; i++) this.b[i] = (this.b[i] + this.a[i]) >>> 0;
      }
    }
    /** @param {int32} k @returns {uint32} */
    export function turned(k) { const o = new K(); for (let i = 0; i < k; i++) o.turn(); return o.b[0] * 100 + o.b[1]; }
    /** @param {int32} k @returns {uint32} */
    export function cutShared(k) { const d = new D(); const e = d; for (let i = 0; i < k; i++) (i % 2 === 0 ? d : e).step(); return d.deck[0]; }
    /** @param {int32} k @returns {int32} */
    export function inPlaceShared(k) { const p = new P(); const q = p; for (let i = 0; i < k; i++) (i % 2 === 0 ? p : q).init(); return p.state[0] * 1000 + p.state[3]; }
    /** @param {int32} k @returns {uint32} */
    export function turnedShared(k) { const o = new K(); const w = o; for (let i = 0; i < k; i++) (i % 2 === 0 ? o : w).turn(); return o.b[0] * 100 + o.b[1]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task TheCellsACallsArgumentsRead_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("cells.mjs", Cells).Module!;
    PrototypeCall[] calls = [new("added", [0]), new("added", [5]), new("peeked", [0]), new("peeked", [5]), new("cut", [0]), new("cut", [3]), new("inPlace", [0]), new("inPlace", [1]), new("inPlace", [2]), new("turned", [0]), new("turned", [1]), new("turned", [3]), new("cutShared", [3]), new("inPlaceShared", [2]), new("turnedShared", [3])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "10", "27", "0", "23", "5", "61", "1004", "5006", "7008", "304", "505", "808", "61", "7008", "808" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>
  /// Global arrays used as a whole (#2668): slices of a table a module's start takes and a function spreads (block/darkcrypt-cobra128576.js),
  /// a slice a function takes (block/darkcrypt-dfc.js) and a variable given one table or another (hash/fugue.js).
  /// </summary>
  private const string Whole = """
    const STREAM = [1, 2, 3, 4, 5, 6, 7, 8];
    const HEAD = STREAM.slice(0, 3);
    const TAIL = STREAM.slice(3, 8);
    /** @param {int32} k @returns {number} */
    export function spread(k) {
      const a = [...HEAD];
      const b = [...TAIL];
      a[0] = k;
      return a[0] + a[2] + b[4];
    }
    /** @param {int32} k @returns {number} */
    export function head(k) { return HEAD[1] + k; }
    /** @param {int32} k @returns {number} */
    export function sliced(k) { const a = STREAM.slice(0, 3); return a[1] + k; }
    const IVA = new Uint32Array([1, 2, 3, 4]);
    const IVB = new Uint32Array([5, 6, 7, 8]);
    class F {
      /** @param {int32} v */
      constructor(v) { this.v = v; /** @type {uint32[]} */ this.state = new Uint32Array(4); }
      reset() {
        /** @type {uint32[]} */
        let iv;
        if (this.v === 1) iv = IVA;
        else iv = IVB;
        for (let i = 0; i < 4; ++i) this.state[i] = iv[i];
      }
      again() {
        /** @type {uint32[]} */
        let iv = IVB;
        if (this.v === 1) iv = IVA;
        for (let i = 0; i < 4; ++i) this.state[i] = iv[i] + 1;
      }
    }
    /** @param {int32} k @returns {number} */
    export function chosen(k) { const f = new F(k); f.reset(); return f.state[2]; }
    /** @param {int32} k @returns {number} */
    export function defaulted(k) { const f = new F(k); f.again(); return f.state[2]; }
    const BASE = [3, 5, 7, 9];
    /** @type {uint32[]} */
    const ROT = new Uint32Array(4);
    for (let i = 0; i < 4; ++i) ROT[i] = OpRot(BASE[i]);
    /** @param {number} v @returns {number} */
    function OpRot(v) { return ((v << 1) | (v >>> 31)) >>> 0; }
    /** @type {uint8[]} */
    const PAD = new Array(4);
    PAD.fill(2);
    /** @param {uint32[]} t @param {uint8[]} p @returns {number} */
    function mix(t, p) { return t[1] + t[3] + p[2] + p.length; }
    /** @type {uint32[]} */
    const BUF = new Uint32Array(4);
    /** @param {int32} k @returns {number} */
    export function tables(k) { return mix(ROT, PAD) + k; }
    /** @param {int32} k @returns {number} */
    export function scratch(k) { BUF[2] = k; const s = BUF[2]; BUF.fill(k >>> 1); const t = BUF[0]; BUF.fill(0); return s + t + BUF[3]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task TheGlobalArraysUsedAsAWhole_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("whole.mjs", Whole).Module!;
    PrototypeCall[] calls = [new("spread", [1]), new("spread", [9]), new("head", [1]), new("head", [9]), new("sliced", [1]), new("sliced", [9]), new("chosen", [1]), new("chosen", [9]), new("defaulted", [1]), new("defaulted", [9]), new("tables", [1]), new("scratch", [6])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "12", "20", "3", "11", "3", "11", "3", "7", "4", "8", "35", "9" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>A list variable given the list another one holds, or one of two, where nothing changes either (#2669, block/kalyna.js, modes/ffx.js).</summary>
  private const string Copies = """
    /** @param {BigInt[]} l @returns {BigInt} */
    function sum(l) { let s = 0n; for (let i = 0; i < l.length; i++) s += l[i]; return s; }
    /** @param {int32} k @returns {number} */
    export function chosen(k) {
      const a = [BigInt(k), 2n];
      const b = [3n, BigInt(k) * 2n];
      let total = 0n;
      for (let r = 0; r < 3; r++) {
        let c = a;
        if (r % 2 !== 0) c = b;
        total += sum(c) + sum(a) + BigInt(a.length);
      }
      return Number(total);
    }
    /** @param {int32} k @returns {number} */
    export function either(k) {
      const a = [BigInt(k), 2n];
      const b = [3n, BigInt(k) * 2n];
      let total = 0n;
      for (let r = 0; r < 3; r++) {
        const c = r % 2 !== 0 ? a : b;
        total += sum(c) + sum(a) + BigInt(a.length);
      }
      return Number(total);
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AListTwoVariablesHold_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("copies.mjs", Copies).Module!;
    PrototypeCall[] calls = [new("chosen", [0]), new("chosen", [5]), new("either", [0]), new("either", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "19", "54", "20", "60" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>An array that may be null, moved into a function and given back to the variable it came from (compression/ppmd.js, #3165).</summary>
  private const string Excluded = """
    class Model {
      /** @param {int32[]} symbols @param {boolean[]} excluded @returns {boolean[]} */
      static exclude(symbols, excluded) {
        /** @type {boolean[]} */
        let set = excluded;
        if (set === null) {
          set = new Array(8);
          for (let s = 0; s < 8; ++s) set[s] = false;
        }
        for (let k = 0; k < symbols.length; ++k) {
          if (symbols[k] >= 0) set[symbols[k]] = true;
        }
        return set;
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {boolean[]} */
      let excluded = null;
      for (let order = 0; order < 3; ++order) {
        if (order === 1 && k > 5) continue;
        excluded = Model.exclude([order + k & 7, -1, order], excluded);
      }
      let n = 0;
      for (let s = 0; s < 8; ++s) if (excluded[s]) n += 1 << s;
      return n;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AnArrayMovedInAndGivenBack_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("excluded.mjs", Excluded).Module!;
    PrototypeCall[] calls = [new("run", [0]), new("run", [3]), new("run", [7])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  private const string Levels = """
    /** @param {int32} k @returns {number} */
    export function g(k) {
      /** @type {float64[]} */
      const base = [];
      /** @type {int32[][]} */
      const rows = [];
      for (let i = 0; i < 4; i++) {
        base.push(k + i);
        /** @type {int32[]} */
        const single = [i];
        rows.push(single);
      }
      base.push(9);
      /** @type {float64[]} */
      let prev = base;
      /** @type {int32[][]} */
      let prevRows = rows;
      for (let level = 0; level < 3; level++) {
        /** @type {float64[]} */
        const next = [];
        /** @type {int32[][]} */
        const nextRows = [];
        for (let i = 0; i + 1 < prev.length; i += 2) {
          next.push(prev[i] + prev[i + 1]);
          nextRows.push(prevRows[i].concat(prevRows[i + 1]));
        }
        for (let i = 0; i < base.length; i++) {
          next.push(base[i]);
          nextRows.push(rows[i]);
        }
          prev = next;
        prevRows = nextRows;
      }
      let total = 0;
      for (let i = 0; i < prev.length; i++) {
        /** @type {int32[]} */
        const r = prevRows[i];
        total += prev[i] + r.length * 100 + r[0];
      }
      return total;
    }
    """;

  /// <summary>A list of numbers and a list of arrays copied once filled, then each level's lists moved in (compression/zstd.js, #3288).</summary>
  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ListsCopiedOnceFilled_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("levels.mjs", Levels).Module!;
    PrototypeCall[] calls = [new("g", [0]), new("g", [3])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
