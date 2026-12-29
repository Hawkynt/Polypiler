using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Functions;

/// <summary>
/// A function value that returns nothing shares a parameter with one that returns a value (#2999; ECMA-262 §10.2.1): it returns
/// undefined, so the place a call through either reaches holds the value or undefined, as Cipher's <c>BlockAbsorber.Finish</c> takes
/// sha256.js's finalizer, which returns nothing, and shake.js's, which returns the padded blocks. A nested function that can end
/// without its value returns undefined there, as a function of the file does. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptVoidCallbackTests {

  private const string Source = """
    class Absorber {
      constructor() { /** @type {number[]} */ this._held = []; }
      /** @param {number} v */
      Feed(v) { this._held.push(v); }
      /**
       * @template T
       * @param {function(number[], number):T} finalize
       * @returns {T}
       */
      Finish(finalize) {
        if (typeof finalize !== 'function') throw new Error('not a function');
        return finalize(this._held.slice(0), this._held.length);
      }
    }
    /** @param {number[]} held @param {number} n @returns {number[][]} */
    function blocks(held, n) { return n === 0 ? [[0]] : [held, [n]]; }
    /** @param {number} count @returns {number} */
    export function run(count) {
      const a = new Absorber();
      for (let i = 0; i < count; i++) a.Feed(i + 1);
      let total = 0;
      a.Finish((held, n) => { total += n * 100; });
      const padded = a.Finish((held, n) => blocks(held, n));
      for (const block of padded) total += block.length * 10 + block[0];
      a.Finish(function (held) { total += held.length * 1000; });
      return total;
    }
    function apply(f, x) { return f(x); }
    /** @param {number} a @returns {number} */
    export function through(a) {
      const r = apply((b) => { if (b > 0) return b * 2; }, a);
      const s = apply(function (b) { return b + 1; }, a);
      return (r === undefined ? -100 : r * 100) + (s === undefined ? -1 : s * 1);
    }
    function hand(f, x) { return f(x); }
    function late(x) { return later(x); }
    function later(x) { return latest(x); }
    function latest(x) { return [x, x + 1]; }
    /** @param {number} a @returns {number} */
    export function typedLate(a) {
      let total = 0;
      hand((b) => { total += b; }, a);
      const r = hand((b) => late(b), a);
      return total + r.length + r[1];
    }
    class Holder {
      constructor() { this.call = null; }
      hold(f) { this.call = f; }
      run(x) { return this.call(x); }
    }
    /** @param {number} a @returns {number} */
    export function held(a) {
      let total = 0;
      const first = new Holder();
      first.hold((b) => { total += b; });
      const nothing = first.run(a);
      const second = new Holder();
      second.hold((b) => b + 1);
      const r = second.run(a);
      return total * 100 + (nothing === undefined ? 10 : 20) + (r === undefined ? -1 : r * 1);
    }
    function either(f, x) { return f(x); }
    /** @param {number} a @returns {number} */
    export function neverEnds(a) {
      let total = 0;
      either((b) => { total += b; }, a);
      if (a < 0) either((b) => { throw new Error('negative'); }, a);
      return total;
    }
    let logged = 0;
    function log(x) { logged += x; }
    function big(x) { if (x > 1) return x; }
    function choose(x) { if (x > 4) return log(x); return big(x); }
    function call(f, x) { return f(x); }
    /** @param {number} a @returns {number} */
    export function yieldsACall(a) {
      logged = 0;
      const r = call((b) => log(b), a);
      const s = call((b) => b + 1, a);
      const chosen = choose(a);
      let kept = big(a);
      if (a > 4) kept = log(a);
      return logged * 100 + (r === undefined ? 7 : 1) + (s === undefined ? -1 : s * 1) + (chosen === undefined ? 10 : 20) + (kept === undefined ? 30 : 60);
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("callbacks.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: one method called with an arrow and a function expression that return nothing and with an
  /// arrow that returns a list; boundaries: nothing fed, which the list-returning finalizer answers with one block, one byte and three.
  /// </summary>
  [TestCase(0.0, 10.0)]
  [TestCase(1.0, 1122.0)]
  [TestCase(3.0, 3344.0)]
  public void ACallbackThatReturnsNothing_SharesTheParameter(double count, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "run", [count])), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method("run").Invoke(null, [count])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Happy path and boundaries: a nested function that returns its value on one branch only returns undefined on the other, just inside
  /// (a positive argument), on (zero) and just outside (a negative one) the branch. The branches compute with the value rather than read
  /// it as it is, which #3002 types apart.
  /// </summary>
  [TestCase(5.0, 1006.0)]
  [TestCase(0.0, -99.0)]
  [TestCase(-1.0, -100.0)]
  public void ANestedFunctionThatCanEndWithoutItsValue_ReturnsUndefined(double a, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "through", [a])), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method("through").Invoke(null, [a])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Boundary: the value-returning callback's type is known only after the one that returns nothing is, through three functions of the
  /// file; the place still holds the list or undefined.
  /// </summary>
  [TestCase(-1.0, 1.0)]
  [TestCase(0.0, 3.0)]
  [TestCase(5.0, 13.0)]
  public void AValueTypedAfterTheCallbackThatReturnsNothing_SharesTheParameter(double a, double expected) => BothYield("typedLate", a, expected);

  /// <summary>Equivalence class: the callbacks reach their call through a field of an object, and the result is a number.</summary>
  [TestCase(-1.0, -90.0)]
  [TestCase(0.0, 11.0)]
  [TestCase(5.0, 516.0)]
  public void CallbacksAFieldHolds_ShareTheResult(double a, double expected) => BothYield("held", a, expected);

  /// <summary>Equivalence class: a callback that never ends but by throwing, beside one that returns nothing, says nothing about the result.</summary>
  [TestCase(0.0, 0.0)]
  [TestCase(5.0, 5.0)]
  public void ACallbackThatOnlyThrows_LeavesTheResultNothing(double a, double expected) => BothYield("neverEnds", a, expected);

  /// <summary>
  /// Equivalence class: what is returned or assigned is a call of a function that returns nothing, which runs and yields undefined - of
  /// a concise arrow, of a function of the file beside one that returns a value, and into a variable that may be undefined.
  /// </summary>
  [TestCase(-1.0, -53.0)]
  [TestCase(2.0, 290.0)]
  [TestCase(5.0, 1553.0)]
  public void ACallThatReturnsNothing_RunsAndYieldsUndefined(double a, double expected) => BothYield("yieldsACall", a, expected);

  /// <summary>Error path: the undefined of a call inside an expression is refused by name, which the IR has no expression for.</summary>
  [Test]
  public void ACallThatReturnsNothingInsideAnExpression_IsRefusedByName() {
    var result = JavaScriptFrontend.Import("snippet.mjs", "let t = 0; function log(x) { t += x; } function big(x) { if (x > 1) return x; } /** @param {number} a */ export function f(a) { const r = a > 4 ? log(a) : big(a); return r === undefined ? -1 : t; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'the undefined of log(a) inside an expression' is not supported yet"));
  }

  private static void BothYield(string function, double a, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [a])), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [a])), Is.EqualTo(expected), "C#");
  }

}
