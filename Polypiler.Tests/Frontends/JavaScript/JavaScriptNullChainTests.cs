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
/// A chain of assignments of <c>null</c> (#3711), <c>this._encryptRK = this._decryptRK = null</c> of
/// <c>block/darkcrypt-shark-e.js</c>: each place gets the null of its own type, as <c>x = null</c> does, and a value of a
/// type of its own is still evaluated once. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptNullChainTests {

  private const string Source = """
    class K {
      constructor() { /** @type {number[][]} */ this.a = null; /** @type {number[][]} */ this.b = null; /** @type {int32[]} */ this.c = null; }
      /** @param {int32} k */
      set(k) { if (k > 0) { this.a = [[1.5, k]]; this.b = [[2.5]]; this.c = [k]; return; } if (k < 0) this.a = this.b = this.c = null; else this.a = this.b = null; }
    }
    /** @param {int32} k @returns {int32} */
    export function fields(k) { const o = new K(); o.set(1); o.set(k); return (o.a === null ? 1 : 0) + (o.b === null ? 2 : 0) + (o.c === null ? 4 : 0); }
    /** @param {int32} k @returns {int32} */
    export function locals(k) { /** @type {string} */ let a = "x"; /** @type {string} */ let b = "y"; if (k > 0) a = b = null; return (a === null ? 1 : 0) + (b === null ? 2 : 0); }
    let calls = 0;
    /** @returns {int32[]} */
    function made() { calls++; return [calls]; }
    /** @param {int32} k @returns {int32} */
    export function numbers(k) { /** @type {int32} */ let a = 1; /** @type {int32} */ let b = 2; if (k > 0) a = b = null; return a + b; }
    /** @param {int32} k */
    export function once(k) { calls = 0; /** @type {int32[]} */ let a = null; /** @type {int32[]} */ let b = null; a = b = made(); return calls * 100 + a[0] * 10 + b[0] + k; }
    class V {
      constructor() { /** @type {number[]} */ this.a = [1]; /** @type {number[]} */ this.b = [2]; }
      tested() { if ((this.a = null) === null) this.b = null; }
      chained() { if ((this.a = this.b = null) === null) this.b = [1]; }
      loose() { if ((this.a = this.b = null) == undefined) this.b = [1]; }
      never() { if ((this.a = this.b = null) === undefined) this.b = [1]; }
      negated() { if ((this.a = this.b = null) !== null) this.b = [1]; }
      given() { if (this.b.length > 5) return [1]; return this.a = this.b = null; }
      handed() { return length(this.a = this.b = null); }
      nulls() { return (this.a === null ? 1 : 0) + (this.b === null ? 2 : 0); }
    }
    /** @param {number[]|null} v @returns {int32} */
    function length(v) { return v === null ? 3 : v.length; }
    /** @param {int32} k @returns {int32} */
    export function tested(k) { const o = new V(); if (k > 0) o.tested(); return o.nulls(); }
    /** @param {int32} k @returns {int32} */
    export function chained(k) { const o = new V(); if (k > 0) o.chained(); return o.nulls(); }
    /** @param {int32} k @returns {int32} */
    export function loose(k) { const o = new V(); if (k > 0) o.loose(); return o.nulls(); }
    /** @param {int32} k @returns {int32} */
    export function never(k) { const o = new V(); if (k > 0) o.never(); return o.nulls(); }
    /** @param {int32} k @returns {int32} */
    export function negated(k) { const o = new V(); if (k > 0) o.negated(); return o.nulls(); }
    /** @param {int32} k @returns {int32} */
    export function given(k) { const o = new V(); const r = k > 0 ? o.given() : [k]; return (r === null ? 10 : 0) + o.nulls(); }
    /** @param {int32} k @returns {int32} */
    export function handed(k) { const o = new V(); return (k > 0 ? o.handed() * 10 : 0) + o.nulls(); }
    /** @param {int32} k @returns {int32} */
    export function unions(k) { let a = k > 3 ? "s" : 1; let b = k > 3 ? 2 : "t"; if (k > 0) a = b = null; return (a === null ? 1 : 0) + (b === null ? 2 : 0); }
    /** @param {int32} k @returns {int32} */
    export function kinds(k) { /** @type {string} */ let a = "x"; /** @type {number[]} */ let b = [1.5]; /** @type {int32[]} */ let c = [2]; if (k > 0) a = b = c = null; return (a === null ? 1 : 0) + (b === null ? 2 : 0) + (c === null ? 4 : 0); }
    /** @param {int32} k @returns {int32} */
    export function keys(k) { /** @type {number[][]} */ const r = [[1], [2], [3]]; let i = 0; if (k > 0) r[i++] = r[i++] = null; return i * 10 + (r[0] === null ? 1 : 0) + (r[1] === null ? 2 : 0) + (r[2] === null ? 4 : 0); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("nullchain.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: fields of arrays of arrays and of an array set to null by a chain of
  /// three places and of two, the chain not run; two locals of strings and two of stated integers, which null + null makes 0;
  /// a call as the value, evaluated once and held by both.
  /// </summary>
  [TestCase("fields", -1, 7)]
  [TestCase("fields", 0, 3)]
  [TestCase("fields", 1, 0)]
  [TestCase("locals", 0, 0)]
  [TestCase("locals", 1, 3)]
  [TestCase("numbers", 0, 3)]
  [TestCase("numbers", 1, 0)]
  [TestCase("once", 0, 111)]
  [TestCase("unions", 0, 0)]
  [TestCase("unions", 1, 3)]
  [TestCase("unions", 4, 3)]
  [TestCase("kinds", 0, 0)]
  [TestCase("kinds", 1, 7)]
  [TestCase("keys", 0, 0)]
  [TestCase("keys", 1, 23)]
  public void EachPlace_GetsTheValueOfTheChain(string function, int argument, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToInt32(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// The value of a store of <c>null</c> inside an expression is <c>null</c>: tested for null and undefined, strictly and
  /// loosely, given back, and handed to a function.
  /// </summary>
  [TestCase("tested", 0, 0)]
  [TestCase("tested", 1, 3)]
  [TestCase("chained", 1, 1)]
  [TestCase("loose", 1, 1)]
  [TestCase("never", 1, 3)]
  [TestCase("negated", 1, 3)]
  [TestCase("given", 0, 0)]
  [TestCase("given", 1, 13)]
  [TestCase("handed", 0, 0)]
  [TestCase("handed", 1, 33)]
  public void AStoreOfNull_InsideAnExpression_IsNull(string function, int argument, int expected)
    => this.EachPlace_GetsTheValueOfTheChain(function, argument, expected);

  /// <summary>Error path: a store of null where nothing gives the null a type is refused by name.</summary>
  [TestCase("if (this.a = this.b = null) this.b = [1];", "the null of this.a = this.b = null inside an expression")]
  [TestCase("return this.a = null;", "the null of this.a = null inside an expression")]
  public void AStoreOfNull_WithoutATypeForIt_IsRefusedByName(string body, string named) {
    var imported = JavaScriptFrontend.Import("untyped.mjs",
      "class K { constructor() { /** @type {number[]} */ this.a = [1]; /** @type {number[]} */ this.b = [2]; } r() { " + body + " } }\n"
      + "/** @param {int32} k @returns {int32} */ export function f(k) { const o = new K(); if (k > 0) o.r(); return o.a === null ? 1 : 0; }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains(named));
  }

  /// <summary>Error path: a constant in the chain, whose assignment JavaScript refuses with a TypeError, is refused.</summary>
  [Test]
  public void AChainOfNull_IntoAConstant_IsRefused() {
    var imported = JavaScriptFrontend.Import("refused.mjs",
      "/** @param {int32} k @returns {int32} */ export function f(k) { /** @type {int32[]} */ let a = [1]; const c = [2]; if (k > 0) a = c = null; return a.length; }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }
}
