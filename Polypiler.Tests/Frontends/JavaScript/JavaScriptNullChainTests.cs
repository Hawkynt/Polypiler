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
    /** @param {int32} k @returns {int32} */
    export function numbers(k) { /** @type {int32} */ let a = 1; /** @type {int32} */ let b = 2; if (k > 0) a = b = null; return a + b; }
    /** @param {int32} k */
    export function once(k) { calls = 0; /** @type {int32[]} */ let a = null; /** @type {int32[]} */ let b = null; a = b = made(); return calls * 100 + a[0] * 10 + b[0] + k; }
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
  public void EachPlace_GetsTheValueOfTheChain(string function, int argument, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToInt32(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Error path: a constant in the chain, whose assignment JavaScript refuses with a TypeError, is refused.</summary>
  [Test]
  public void AChainOfNull_IntoAConstant_IsRefused() {
    var imported = JavaScriptFrontend.Import("refused.mjs",
      "/** @param {int32} k @returns {int32} */ export function f(k) { /** @type {int32[]} */ let a = [1]; const c = [2]; if (k > 0) a = c = null; return a.length; }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }
}
