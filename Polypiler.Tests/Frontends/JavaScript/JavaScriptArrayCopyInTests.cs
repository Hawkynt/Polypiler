using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// An Array that one place makes with its length and another a list (#2453): the argument of a call through a function value
/// is the list the parameter is, as that of a direct call is (#2372); an array handed to a parameter that only reads it is a copy
/// of it - a list where the parameter is one, an array where it is one - and <c>slice</c> with positions copies a part of an
/// array of BigInts. Nobody writes the copy, so nobody sees it is one. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayCopyInTests {

  private const string Source = """
    class Absorber {
      /** @param {int} n @param {function(byte[]):void} process */
      constructor(n, process) {
        /** @type {function(byte[]):void} */
        this._process = process;
        /** @type {byte[]} */
        this._held = new Array(n).fill(0);
      }
      /** @param {byte[]} data */
      Absorb(data) {
        for (let i = 0; i < data.length; i++) this._held[i % this._held.length] = data[i];
        this._process(this._held);
      }
    }
    class Sponge {
      constructor() {
        this.sum = 0;
        this._abs = new Absorber(4, block => this._absorb(block));
      }
      /** @param {uint8[]} block */
      _absorb(block) { for (let i = 0; i < block.length; i++) this.sum = (this.sum + block[i] * (i + 1)) | 0; }
      run(n) {
        const extra = [];
        for (let i = 0; i < n; i++) extra.push(i);
        this._absorb(extra);
        const d = [1, 2, 3, 4, 5];
        this._abs.Absorb(d);
        return this.sum;
      }
    }
    /** @param {uint8[]} block @returns {number} */
    function sum(block) { let s = 0; for (let i = 0; i < block.length; i++) s = (s + block[i] * (i + 1)) | 0; return s; }
    /** @param {uint8[]} a @param {uint8[]} b @returns {uint8[]} */
    function xor(a, b) { const out = []; for (let i = 0; i < a.length; i++) out.push(a[i] ^ b[i]); return out; }
    /** @param {BigInt[]} xs @param {BigInt} k @returns {BigInt[]} */
    function g(xs, k) { const out = []; for (let i = 0; i < 4; i++) out.push(xs[i] + k); return out; }
    /** @param {BigInt[]} xs @param {BigInt} k @returns {BigInt[]} */
    function h(xs, k) { /** @type {BigInt[]} */ const out = new Array(4); for (let i = 0; i < 4; i++) out[i] = xs[i] + k; return out; }
    export function sponge(n) { return new Sponge().run(n); }
    export function forwarded(n) {
      const extra = [];
      for (let i = 0; i < n; i++) extra.push(i);
      const held = new Array(4).fill(1);
      held[0] = 9;
      const through = b => sum(b);
      return sum(extra) + through(held);
    }
    export function rows(n) {
      const grown = [];
      for (let i = 0; i < n; i++) grown.push(i + 1);
      /** @type {uint8[][]} */
      const table = [new Array(n).fill(3), new Array(n).fill(5)];
      table[1][n - 1] = 9;
      const r = xor(table[0], grown);
      const q = xor(grown, table[1]);
      return r[0] * 1000 + r[n - 1] * 100 + q[0] * 10 + q[n - 1];
    }
    export function halves(a) {
      const g0 = g([BigInt(a) << 64n, 2n, 3n, 4n], 1n);
      let y = g0.slice(0, 4);
      for (let i = 0; i < 3; i++) { const r = g(y, BigInt(i)); y = r.slice(0, 4); }
      return Number((y[0] >> 62n) + y[3]);
    }
    export function sliced(a, from, to) {
      /** @type {BigInt[]} */
      const K = [BigInt(a) << 64n, 2n, 3n, 4n];
      let y = h(K, 1n).slice(from, to);
      let s = BigInt(y.length) * 1000n;
      for (let i = 0; i < y.length; i++) s += y[i] >> 60n;
      return Number(s);
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("copy.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Run(string function, params object[] arguments) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted));
    return interpreted;
  }

  /// <summary>Happy path and boundary: a field callback hands the held block to a method lists reach too; no list, an empty one and one of one element.</summary>
  [TestCase(4.0, 54.0)]
  [TestCase(0.0, 34.0)]
  [TestCase(1.0, 34.0)]
  public void CallbackOfAField_TakesTheBlock(double count, double expected)
    => Assert.That(Run("sponge", count), Is.EqualTo(expected));

  /// <summary>Equivalence class: an arrow a local holds forwards an Array to a parameter a list reaches as well.</summary>
  [TestCase(4.0, 38.0)]
  [TestCase(0.0, 18.0)]
  public void ArrowOfALocal_ForwardsTheArray(double count, double expected)
    => Assert.That(Run("forwarded", count), Is.EqualTo(expected));

  /// <summary>Equivalence class: an element of an array of arrays handed to a parameter that only reads it, beside a list; one element and four.</summary>
  [TestCase(4.0, 2753.0)]
  [TestCase(1.0, 2288.0)]
  public void ElementOfAnArrayOfArrays_IsCopiedIntoTheList(double count, double expected)
    => Assert.That(Run("rows", count), Is.EqualTo(expected));

  /// <summary>Equivalence class: a list handed to a parameter that an array literal makes an array is copied into one.</summary>
  [TestCase(1.0, 12.0)]
  [TestCase(3.0, 20.0)]
  public void ListIntoAnArrayParameter_IsCopied(double value, double expected)
    => Assert.That(Run("halves", value), Is.EqualTo(expected));

  /// <summary>Boundaries of slice on BigInts: the whole array, a middle part, a negative start, an end before the start, a fraction and a NaN, a start before the first element.</summary>
  [TestCase(1.0, 0.0, 4.0, 4016.0)]
  [TestCase(1.0, 1.0, 3.0, 2000.0)]
  [TestCase(1.0, -2.0, 99.0, 2000.0)]
  [TestCase(1.0, 3.0, 1.0, 0.0)]
  [TestCase(5.0, 0.5, double.NaN, 0.0)]
  [TestCase(5.0, -9.0, 2.0, 2080.0)]
  public void SliceOfBigInts_CopiesThePart(double value, double from, double to, double expected)
    => Assert.That(Run("sliced", value, from, to), Is.EqualTo(expected));

  /// <summary>
  /// Boundary: a parameter that writes an element is no read-only one; an Array of Arrays and a list both reaching it make the Array
  /// hold lists (#2511), and node's 2 comes out.
  /// </summary>
  [Test]
  public void WrittenParameter_TakesTheList() {
    var result = JavaScriptFrontend.Import("m.mjs", Written("new Array(2).fill(3)", "uint8[][]"));
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(2.0));
  }

  /// <summary>
  /// Error path: a typed array another place holds - an element of an Array - and a list both reaching a parameter that writes an
  /// element stay refused, since a copy would hide the write.
  /// </summary>
  [Test]
  public void WrittenParameter_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("m.mjs", Written("new Uint8Array(2).fill(3)", "Uint8Array[]")).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'uint8[] another place may hold where a list is expected' is not supported yet"));

  private static string Written(string row, string rows) => $$"""
    /** @param {uint8[]} a @param {uint8[]} b */
    function put(a, b) { a[0] = b[0]; }
    export function f() {
      const grown = []; grown.push(1, 2);
      /** @type {{{rows}}} */
      const rows = [{{row}}];
      put(rows[0], grown);
      put(grown, rows[0]);
      return grown[0] + rows[0][0];
    }
    """;

}
