using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-bigint-words.feature</c> (#3224): the emitted class run by a Java program and listed by javap.</summary>
[Binding, Scope(Feature = "BigInt words in a long on the JVM")]
public sealed class JvmBigIntWordSteps {

  private IrModule? _module;
  private string _printed = "";
  private string[] _methods = [];
  private string _code = "";

  // Splitmix64 by Sebastiano Vigna (public domain); the values of the scenarios are those of node for this text.
  [Given("^the JavaScript module of a splitmix64 step written with BigInt helpers$")]
  public void Mixer() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function xor(a, b) { let word = a; word = word ^ b; return word; }
    /** @param {bigint} value @param {number} count @returns {bigint} */
    function shift(value, count) { let word = value; word = word >> BigInt(count); return word; }
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function times(a, b) { let word = a & M; word = (word * b) & M; return word; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = (BigInt(text) + 0x9E3779B97F4A7C15n) & M;
      z = times(xor(z, shift(z, 30)), 0xBF58476D1CE4E5B9n);
      z = times(xor(z, shift(z, 27)), 0x94D049BB133111EBn);
      return xor(z, shift(z, 31)).toString();
    }
    """);

  [Given("^the JavaScript module of a factorial written with BigInt$")]
  public void Factorial() => this.Import("""
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function times(a, b) { let product = a; product = product * b; return product; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let product = 1n;
      for (let i = 2n; i <= BigInt(text); i++) product = times(product, i);
      return product.toString();
    }
    """);

  [Given("^the JavaScript module of a mixer whose helper cuts products to 64 bits$")]
  public void Cutting() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} value @returns {bigint} */
    function cut(value) { let word = value & M; word = word ^ (word >> 32n); return word; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = BigInt(text);
      z = cut(z * 0xBF58476D1CE4E5B9n + 0x9E3779B97F4A7C15n);
      z = cut(z * 0x94D049BB133111EBn - 1n);
      return z.toString();
    }
    """);

  [Given("^the JavaScript module of a mixer that adds to a word inside of an argument$")]
  public void AssignedInAnArgument() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} x @param {number} n @param {bigint} y @returns {bigint} */
    function rot(x, n, y) { const cut = x & M; return (((cut << BigInt(n)) | (cut >> BigInt(64 - n))) & M) ^ (y & M); }
    /** @param {bigint} seed @returns {bigint} */
    function mix(seed) {
      let a = seed & M, b = (seed ^ 0x9E3779B97F4A7C15n) & M;
      for (let i = 0; i < 4; i++) { b = rot(b, 46, a += b); b = rot(b, 36, a += b); }
      return (a & M) ^ b;
    }
    /** @param {string} text @returns {string} */
    export function run(text) { return mix(BigInt(text)).toString(); }
    """);

  [Given("^the JavaScript module of a mixer that gives the whole value of such an addition$")]
  public void AssignedAndGiven() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} seed @returns {bigint} */
    function twice(seed) { let a = seed & M; const sum = (a += seed & M); return sum; }
    /** @param {string} text @returns {string} */
    export function run(text) { return twice(BigInt(text)).toString(); }
    """);

  [Given("^the JavaScript module of a mixer that is exported and called by the module itself$")]
  public void Exported() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} value @returns {bigint} */
    export function mix(value) { let word = value; word = ((word ^ (word >> 30n)) * 0xBF58476D1CE4E5B9n) & M; word = word ^ (word >> 27n); return word; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = BigInt(text) & M;
      z = mix((z + 0x9E3779B97F4A7C15n) & M);
      z = mix(z ^ 5n);
      return z.toString();
    }
    """);

  [Given("^the JavaScript module of a factorial whose product is exported$")]
  public void ExportedProduct() => this.Import("""
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    export function times(a, b) { let product = a; product = product * b; return product; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let product = 1n;
      for (let i = 2n; i <= BigInt(text); i++) product = times(product, i);
      return product.toString();
    }
    """);

  [Given("^the JavaScript module of an exported round over an array of BigInt that a function makes$")]
  public void Rounds() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint[]} v @param {bigint} x */
    export function round(v, x) {
      v[0] = (v[0] + v[1] + x) & M;
      v[1] = v[1] ^ v[0];
      v[1] = ((v[1] >> 24n) | (v[1] << 40n)) & M;
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const v = [];
      for (let i = 0; i < 2; i++) v[i] = (BigInt(text) + BigInt(i)) & M;
      for (let i = 0; i < 12; i++) round(v, BigInt(i));
      return (v[0] ^ v[1]).toString();
    }
    """);

  [Given("^the JavaScript module of an array of powers of BigInt$")]
  public void Powers() => this.Import("""
    /** @param {string} text @returns {string} */
    export function run(text) {
      const powers = [BigInt(text)];
      for (let i = 1; i < 18; i++) powers[i] = powers[i - 1] * BigInt(text);
      return powers[17].toString();
    }
    """);

  [Given("^the JavaScript module of a mixer whose helper takes the high half of a product$")]
  public void Halving() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} value @returns {bigint} */
    function half(value) { let high = value; high = high >> 64n; return high; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = BigInt(text);
      z = half(z * 0xBF58476D1CE4E5B9n);
      return z.toString();
    }
    """);

  [Given("^the JavaScript module of a helper that adds 8 bytes of a number of BigInt from bit (0|8) on$")]
  public void Bytes(int first) => this.Import($$"""
    /** @param {bigint} x @returns {number} */
    function bytes(x) { let sum = 0; for (let i = 0; i < 8; i++) sum += Number((x >> BigInt(8 * i + {{first}})) & 0xffn); return sum; }
    /** @param {string} text @returns {string} */
    export function run(text) { return bytes(BigInt(text)).toString(); }
    """);

  [Given("^the JavaScript module of a hash whose rounds are methods over an array of BigInt$")]
  public void Methods() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    class Hash {
      constructor() { this.rounds = 0; }
      /** @param {bigint} v @param {number} n @returns {bigint} */
      rotl(v, n) { let word = v; word = ((word << BigInt(n)) | (word >> BigInt(64 - n))) & M; return word; }
      /** @param {bigint[]} v @param {bigint} m */
      absorb(v, m) {
        this.rounds++;
        v[0] = (v[0] + (v[1] ^ m)) & M;
        v[1] = this.rotl(v[1], 13) ^ v[0];
      }
      /** @param {string} text @returns {bigint} */
      hash(text) {
        const v = [0x736f6d6570736575n, 0x646f72616e646f6dn];
        for (let i = 0; i < 6; i++) this.absorb(v, (BigInt(text) + BigInt(i)) & M);
        return v[0] ^ v[1];
      }
    }
    /** @param {string} text @returns {string} */
    export function run(text) { const hash = new Hash(); return hash.hash(text).toString(); }
    """);

  [Given("^the JavaScript module of a factorial whose product is a method$")]
  public void MethodProduct() => this.Import("""
    class Factorial {
      constructor() { this.steps = 0; }
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      times(a, b) { let product = a; this.steps++; product = product * b; return product; }
      /** @param {string} text @returns {bigint} */
      of(text) {
        let product = 1n;
        for (let i = 2n; i <= BigInt(text); i++) product = this.times(product, i);
        return product;
      }
    }
    /** @param {string} text @returns {string} */
    export function run(text) { const factorial = new Factorial(); return factorial.of(text).toString(); }
    """);

  [Given("^the JavaScript module of a power of BigInt that is cut to 64 bits and added to another one$")]
  public void CutPower() => this.Import("""
    /** @param {bigint} v @returns {bigint} */
    export function wide(v) { let z = v; z = z * z; return z * z; }
    /** @param {string} text @returns {string} */
    export function run(text) { return (BigInt.asUintN(64, wide((BigInt(text) << 40n) + 3n)) + wide(BigInt(text) << 70n)).toString(); }
    """);

  [Given("^the JavaScript module of a generator that keeps words of BigInt in the fields \"_a\" and \"_b\"$")]
  public void State() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }
    class Generator {
      /** @param {bigint} seed */
      constructor(seed) { this._a = cut(seed); this._b = cut(0x9E3779B97F4A7C15n); }
      /** @returns {bigint} */
      next() {
        const result = this._a;
        const mixed = cut(this._b * 0xD1342543DE82EF95n);
        this._b = cut(this._a + mixed);
        this._a = cut((mixed << 27n) | (mixed >> 37n));
        return cut(result + this._b);
      }
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const generator = new Generator(BigInt(text));
      let sum = 0n;
      for (let i = 0; i < 5; i++) sum = sum ^ generator.next();
      return sum.toString();
    }
    """);

  [Given("^the JavaScript module of a generator that keeps 128 bits of BigInt in the field \"_state\"$")]
  public void WideState() => this.Import("""
    const W = 0x100000000000000000000000000000000n;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word % W; return word; }
    class Generator {
      /** @param {bigint} seed */
      constructor(seed) { this._state = cut(seed); }
      /** @returns {bigint} */
      next() {
        this._state = cut(this._state * 0x2360ED051FC65DA44385DF649FCCF645n + 0x5851F42D4C957F2D14057B7EF767814Fn);
        let high = this._state;
        high = high >> 64n;
        return high;
      }
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const generator = new Generator(BigInt(text));
      generator.next();
      generator.next();
      return generator.next().toString();
    }
    """);

  [Given("^the JavaScript module of a generator that keeps words of BigInt in an array in the field \"_state\"$")]
  public void StateArray() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }
    class Generator {
      /** @param {bigint} seed */
      constructor(seed) {
        this._state = new Array(16).fill(0n);
        this._p = 0;
        let mix = cut(seed);
        for (let i = 0; i < 16; i++) { mix = cut(mix * 0xD1342543DE82EF95n + 0x9E3779B97F4A7C15n); this._state[i] = mix; }
      }
      /** @returns {bigint} */
      next() {
        const s0 = this._state[this._p];
        this._p = (this._p + 1) & 15;
        let s1 = this._state[this._p];
        s1 = s1 ^ cut(s1 << 31n);
        this._state[this._p] = s1 ^ s0 ^ (s1 >> 11n) ^ (s0 >> 30n);
        return cut(this._state[this._p] * 1181783497276652981n);
      }
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const generator = new Generator(BigInt(text));
      let sum = 0n;
      for (let i = 0; i < 40; i++) sum = sum ^ generator.next();
      return sum.toString();
    }
    """);

  [Given("^the JavaScript module of a generator whose method gives the array in the field \"_state\" to its caller$")]
  public void StateArrayGivenAway() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }
    class Generator {
      /** @param {bigint} seed */
      constructor(seed) {
        this._state = new Array(16).fill(0n);
        this._p = 0;
        let mix = cut(seed);
        for (let i = 0; i < 16; i++) { mix = cut(mix * 0xD1342543DE82EF95n + 0x9E3779B97F4A7C15n); this._state[i] = mix; }
      }
      /** @returns {bigint} */
      next() {
        const s0 = this._state[this._p];
        this._p = (this._p + 1) & 15;
        let s1 = this._state[this._p];
        s1 = s1 ^ cut(s1 << 31n);
        this._state[this._p] = s1 ^ s0 ^ (s1 >> 11n) ^ (s0 >> 30n);
        return cut(this._state[this._p] * 1181783497276652981n);
      }
      /** @returns {bigint[]} */
      state() { return this._state; }
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const generator = new Generator(BigInt(text));
      let sum = 0n;
      for (let i = 0; i < 40; i++) sum = sum ^ generator.next();
      return sum.toString();
    }
    """);

  [Given("^the JavaScript module of a function that reads at most (8|9) bytes of a seed as a BigInt$")]
  public void Seed(int bytes) => this.Import($$"""
    /** @param {uint8[]} seed @returns {bigint} */
    function read(seed) {
      let value = 0n;
      for (let i = 0; i < Math.min(seed.length, {{bytes}}); ++i) value = value | (BigInt(seed[i]) << BigInt(i * 8));
      return value;
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      /** @type {uint8[]} */
      const seed = [];
      for (let i = 0; i < Number(BigInt(text)); i++) seed.push((i * 37 + 129) & 255);
      return read(seed).toString();
    }
    """);

  [Given("^the JavaScript module of a generator that gathers at most (8|9) bytes of a seed in the field \"_state\"$")]
  public void GatheredState(int bytes) => this.Import($$"""
    class Generator {
      constructor() { this._state = 0n; }
      /** @param {uint8[]} seed */
      seed(seed) {
        this._state = 0n;
        for (let i = 0; i < Math.min(seed.length, {{bytes}}); ++i) this._state = (this._state << 8n) | BigInt(seed[i]);
      }
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      /** @type {uint8[]} */
      const seed = [];
      for (let i = 0; i < Number(BigInt(text)); i++) seed.push((i * 37 + 129) & 255);
      const generator = new Generator();
      generator.seed(seed);
      return generator._state.toString();
    }
    """);

  [Given("^the JavaScript module of a xoshiro256\\+ generator that cuts its state only where it reads it$")]
  public void GivenAStateReadLow() => this.ImportXoshiro("", "word");

  [Given("^the JavaScript module of a xoshiro256\\+ generator that also compares its state with a number$")]
  public void GivenAStateReadWhole() => this.ImportXoshiro("/** @returns {bigint} */ size() { return this._s0 > M ? 1n : 0n; }", "(word * 2n + generator.size())");

  /// <summary>The step of xoshiro256+ as Cipher writes it: no mask where the state is shifted and stored.</summary>
  private void ImportXoshiro(string member, string result) => this.Import($$"""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { return v & M; }
    /** @param {bigint} v @param {bigint} n @returns {bigint} */
    function rotate(v, n) { const word = v & M; return ((word << n) | (word >> (64n - n))) & M; }
    export class Generator {
      /** @param {bigint} seed */
      constructor(seed) { this._s0 = seed; this._s1 = seed * 0x9E3779B97F4A7C15n; this._s2 = 3n; this._s3 = 4n; }
      /** @returns {bigint} */
      next() {
        const result = cut(this._s0 + this._s3);
        const t = this._s1 << 17n;
        this._s2 = this._s2 ^ this._s0;
        this._s3 = this._s3 ^ this._s1;
        this._s1 = this._s1 ^ this._s2;
        this._s0 = this._s0 ^ this._s3;
        this._s2 = this._s2 ^ t;
        this._s3 = rotate(this._s3, 45n);
        return result;
      }
      {{member}}
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const generator = new Generator(BigInt(text));
      let word = 0n;
      for (let i = 0; i < 10; i++) word = generator.next();
      return {{result}}.toString();
    }
    """);

  // The words are two of the secret of wyhash by Wang Yi (public domain); the values of the scenarios are those of node.
  [Given("^the JavaScript module of a mixer that (folds the 128 bits of a product to 64|keeps the 128 bits of a folded product)$")]
  public void GivenAFoldedProduct(string what) => this.Import($$"""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function fold(a, b) { const product = cut(a) * cut(b); return {{(what.StartsWith("folds", StringComparison.Ordinal) ? "cut(product ^ (product >> 64n))" : "product ^ (product >> 64n)")}}; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = BigInt(text);
      for (let i = 0; i < 4; i++) z = fold(z ^ 0xa0761d6478bd642fn, z + 0xe7037ed1a0b428dbn);
      return z.toString();
    }
    """);

  // The step of lehmer64 by Daniel Lemire (Apache-2.0), as Cipher writes it; the values of the scenarios are those of node.
  [Given("^the JavaScript module of a multiplicative generator (with a state of 128 bits|that also gives its whole state)$")]
  public void GivenAStateOf128Bits(string what) => this.Import($$"""
    const M = 0xFFFFFFFFFFFFFFFFn;
    const W = 0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFn;
    export class Generator {
      /** @param {bigint} seed */
      constructor(seed) {
        const word = seed & M;
        /** @type {bigint} */
        this._state = ((word << 64n) | (word ^ M)) & W;
      }
      /** @returns {bigint} */
      next() { this._state = (this._state * 0xda942042e4dd58b5n) & W; return (this._state >> 64n) & M; }
      {{(what.StartsWith("that", StringComparison.Ordinal) ? "/** @returns {bigint} */ whole() { return this._state; }" : "")}}
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const generator = new Generator(BigInt(text));
      let word = 0n;
      for (let i = 0; i < 10; i++) word = generator.next();
      return {{(what.StartsWith("that", StringComparison.Ordinal) ? "generator.whole()" : "word")}}.toString();
    }
    """);

  // The step of PCG by Melissa O'Neill (Apache-2.0), as Cipher writes it; the values of the scenarios are those of node.
  [Given("^the JavaScript module of a generator that hands a state of 128 bits to its methods(| and gives it whole)$")]
  public void GivenAStateOf128BitsInCalls(string what) => this.Import($$"""
    const M = 0xFFFFFFFFFFFFFFFFn;
    const W = 0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFn;
    export class Generator {
      /** @param {bigint} seed */
      constructor(seed) {
        const word = seed & M;
        /** @type {bigint} */
        this._state = ((word << 64n) | (word ^ M)) & W;
        /** @type {bigint} */
        this.FACTOR = 0x2360ED051FC65DA44385DF649FCCF645n;
      }
      /** @param {bigint} s @returns {bigint} */
      _step(s) { const next = (s * this.FACTOR + 0x5851F42D4C957F2D14057B7EF767814Fn) & W; return next; }
      /** @param {bigint} s @returns {bigint} */
      _mix(s) { const count = Number(s >> 122n); let word = (s ^ (s >> 64n)) & M; if (count > 0) word = ((word >> BigInt(count)) | (word << BigInt(64 - count))) & M; return word; }
      /** @returns {bigint} */
      next() { this._state = this._step(this._state); return this._mix(this._state); }
      {{(what.Length > 0 ? "/** @returns {bigint} */ whole() { return this._state; }" : "")}}
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const generator = new Generator(BigInt(text));
      let word = 0n;
      for (let i = 0; i < 4; i++) word = (word ^ generator.next()) & M;
      return {{(what.Length > 0 ? "generator.whole()" : "word")}}.toString();
    }
    """);

  // Two of the five components of LFSR258 by Pierre L'Ecuyer, as Cipher writes them; the values of the scenarios are those of node.
  [Given("^the JavaScript module of a generator that checks its seed (word by word|by a difference)$")]
  public void GivenACheckedState(string what) => this.Import($$"""
    const M = 0xFFFFFFFFFFFFFFFFn;
    export class Generator {
      /** @param {bigint} seed */
      constructor(seed) {
        /** @type {bigint} */
        this._a = seed & M;
        /** @type {bigint} */
        this._b = (seed ^ 0x9E3779B97F4A7C15n) & M;
      }
      /** @returns {boolean} */
      small() { return {{(what.StartsWith("word", StringComparison.Ordinal) ? "this._a < 2n || this._b < 512n" : "this._a - this._b < -512n")}}; }
      /** @returns {bigint} */
      next() {
        let b = ((this._a << 1n) ^ this._a) >> 53n;
        this._a = ((this._a & 0xFFFFFFFFFFFFFFFEn) << 10n) ^ b;
        b = ((this._b << 24n) ^ this._b) >> 50n;
        this._b = ((this._b & 0xFFFFFFFFFFFFFE00n) << 5n) ^ b;
        return (this._a ^ this._b) & M;
      }
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const generator = new Generator(BigInt(text));
      let word = generator.small() ? 1n : 2n;
      for (let i = 0; i < 6; i++) word = ((word * 31n) ^ generator.next()) & M;
      return (generator.small() ? word ^ 1n : word).toString();
    }
    """);

  // The values of the scenarios are those of node.
  [Given("^the JavaScript module of a mixer that shifts (words|numbers of 80 bits) by any count$")]
  public void GivenAnyCount(string what) => this.Import($$"""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }
    /** @param {bigint} z @param {number} n @returns {bigint} */
    function mix(z, n) { return cut({{(what == "words" ? "z" : "(z * 65537n)")}} >> BigInt(n)) ^ cut(z << BigInt(n + 3)); }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = cut(BigInt(text));
      for (const n of [-70, -64, -5, 0, 7, 60, 63, 64, 90]) z = cut(z * 0x9E3779B97F4A7C15n + mix(z, n) + 1n);
      return z.toString();
    }
    """);

  private void Import(string source) {
    var imported = JavaScriptFrontend.Import("Words.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = JvmEmitter.Legalize(imported.Module! with { Name = "Words" }, () => PrecomputedImplementations.Module);
  }

  [When("^it is translated to JVM bytecode and run by java with (-?[0-9]+)$")]
  public void Run(string argument) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-bigint-words-").FullName;
    try {
      var files = JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
      foreach (var file in files)
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"),
        $"public class Harness {{ public static void main(String[] args) {{ System.out.println(Words.run(\"{argument}\")); }} }}\n");
      this._printed = JvmTools.Harness(work);
      // The methods of the module, without the helpers of the backend, and the code of its classes, which call them too.
      this._code = JvmTools.Listing(work, ["-p", "-c", .. files.Select(file => file.Path).Where(path => path.EndsWith(".class", StringComparison.Ordinal))]);
      this._methods = [.. JvmTools.Listing(work, ["-p", "Words.class"]).Split('\n').Select(line => line.Trim()).Where(line => line.Contains('(', StringComparison.Ordinal) && !line.Contains('$', StringComparison.Ordinal))];
    } finally {
      Directory.Delete(work, true);
    }
  }

  [Then("^java prints ([0-9]+)$")]
  public void Prints(string expected) => Assert.That(this._printed, Is.EqualTo(expected));

  [Then("^the methods \"(.+)\", \"(.+)\" and \"(.+)\" of the class take and give \"(.+)\"$")]
  public void Take(string first, string second, string third, string type) {
    foreach (var name in new[] { first, second, third })
      Assert.That(this._methods.Single(line => line.Contains($" {name}(", StringComparison.Ordinal)), Does.Contain($"{type} {name}({type}"));
  }

  [Then("^the method \"(.+)\" of the class takes \"(.+)\"$")]
  public void Takes(string name, string type) => Assert.That(this._methods.Single(line => line.Contains($" {name}(", StringComparison.Ordinal)), Does.Contain($" {name}({type})"));

  [Then("^the module calls \"(.+)\", which takes \"(.+)\"$")]
  public void Calls(string name, string type) {
    Assert.That(this._code, Does.Contain($" {name}({type})"));
    Assert.That(this._code.Split('\n').Where(line => line.Contains("invokestatic", StringComparison.Ordinal) && (line.Contains($"Method {name}:", StringComparison.Ordinal) || line.Contains($"Method Words.{name}:", StringComparison.Ordinal))), Is.Not.Empty);
  }

  [Then("^the class \"(.+)\" has the field \"(.+)\" of the type \"(.+)\"$")]
  public void HasField(string type, string field, string java) {
    var lines = this._code.Split('\n').Select(line => line.Trim()).SkipWhile(line => !line.Contains($"class {type} ", StringComparison.Ordinal));
    Assert.That(lines.TakeWhile(line => line != "}"), Has.Some.EqualTo($"public {java} {field};"));
  }

  /// <summary>Looks at the arithmetic of a method; the result it gives others is made of its word by a helper.</summary>
  [Then("^the method \"(.+)\" of the class computes nothing with \"(.+)\"$")]
  public void ComputesNothing(string name, string type) {
    var body = this._code.Split('\n').Select(line => line.Trim()).SkipWhile(line => !line.EndsWith($" {name}();", StringComparison.Ordinal)).Skip(1).TakeWhile(line => line.Length > 0).ToList();
    Assert.That(body, Has.Some.Contains("lmul"));
    Assert.That(body.Where(line => line.Contains("invokevirtual", StringComparison.Ordinal) && line.Contains($"Method {type.Replace('.', '/')}.", StringComparison.Ordinal)), Is.Empty);
  }

  [Then("^no method of the class takes or gives \"(.+)\"$")]
  public void TakesNone(string type) => Assert.That(this._methods, Is.Not.Empty.And.None.Contains(type));

  /// <summary>Looks at the methods written in the module; the helpers, whose names begin with $, may multiply, the one that reads a text does.</summary>
  [Then("^the functions of the module (multiply|never multiply) \"(.+)\"$")]
  public void Multiplies(string how, string type) {
    var own = this.Own();
    Assert.That(own, Has.Some.Contains(" fold"));
    var product = own.Where(line => line.Contains(type.Replace('.', '/') + ".multiply:", StringComparison.Ordinal));
    Assert.That(product, how == "multiply" ? Is.Not.Empty : Is.Empty);
  }

  [Then("^the functions of the module (add|never add) \"(.+)\"$")]
  public void Adds(string how, string type) {
    var own = this.Own();
    Assert.That(own, Has.Some.Contains(how == "add" ? " twice(" : " mix("));
    var sums = own.Where(line => line.Contains(type.Replace('.', '/') + ".add:", StringComparison.Ordinal));
    Assert.That(sums, how == "add" ? Is.Not.Empty : Is.Empty);
  }

  [Then("^the functions of the module (shift|never shift) \"(.+)\"$")]
  public void Shifts(string how, string type) {
    var own = this.Own();
    Assert.That(own, Has.Some.Contains(" mix"));
    var shifts = own.Where(line => line.Contains(type.Replace('.', '/') + ".shift", StringComparison.Ordinal));
    Assert.That(shifts, how == "shift" ? Is.Not.Empty : Is.Empty);
  }

  /// <summary>The code without the helpers of the backend.</summary>
  private List<string> Own() {
    var own = new List<string>();
    var helper = false;
    foreach (var line in this._code.Split('\n')) {
      if (line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith("   ", StringComparison.Ordinal) && line.Contains('('))
        helper = line.Contains(" $", StringComparison.Ordinal);
      if (!helper)
        own.Add(line);
    }

    return own;
  }

}
