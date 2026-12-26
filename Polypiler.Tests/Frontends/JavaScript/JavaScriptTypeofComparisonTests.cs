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
/// The flows of a branch whose <c>typeof</c> test the type of its variable decides against reach nothing (#2935; ECMA-262
/// §13.5.3), as the lowering leaves the branch out (#2373): the <c>Feed(data)</c> of asymmetric/ntru.js pushes <c>data</c>
/// where <c>typeof data === 'number'</c>, which a <c>uint8[]</c> never is. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptTypeofComparisonTests {

  private const string Source = """
    export class H {
      constructor() { this.inputBuffer = [0]; }
      /** @param {uint8[]} data - input bytes */
      Feed(data) {
        if (data === null || data === undefined) return;
        if (typeof data === 'string') {
          for (let i = 0; i < data.length; i++) this.inputBuffer.push(data.charCodeAt(i) & 0xFF);
          return;
        }
        if ('number' == typeof data) {
          this.inputBuffer.push(data);
          return;
        }
        if (typeof data !== 'object') this.inputBuffer.push(data);
        else for (let i = 0; i < data.length; i++) this.inputBuffer.push(data[i]);
        if (!(typeof data != 'boolean')) this.inputBuffer.push(data);
      }
      /** @returns {number} */
      Result() { const m = this.inputBuffer; this.inputBuffer = [0]; let s = 0; for (let i = 0; i < m.length; i++) s = s * 7 + m[i]; return s; }
    }
    /** @param {uint8[]} a @param {uint8[]} b @returns {number} */
    export function f(a, b) { const h = new H(); h.Feed(a); h.Feed(b); return h.Result(); }
    function g(x) { const b = []; if (typeof x === 'number') b.push(x); else b.push(x.length); return b[0]; }
    /** @returns {number} */
    export function either() { return g(1) + g("ab"); }
    /** @param {int32} x @returns {int32} */
    function twice(x) { return x * 2; }
    class P { constructor() { this.v = 3; } }
    /**
     * @param {string} s
     * @param {boolean} b
     * @param {string|null} nul
     * @param {string} [opt]
     * @returns {number}
     */
    export function ofEachKind(s, b, nul, opt) {
      const out = [1];
      if (typeof s === 'number') out.push(s);
      if (typeof b === 'number') out.push(b);
      const big = 5n;
      if (typeof big === 'number') out.push(big);
      const fn = twice;
      if (typeof fn === 'number') out.push(fn);
      const z = [2];
      if (typeof z === 'number') out.push(z);
      const p = new P();
      if (typeof p === 'number') out.push(p);
      const m = new Map();
      m.set("a", 1);
      if (typeof m === 'number') out.push(m);
      if (big > 3n && z.length === 1 && fn(1) === 2 && p.v === 3) out.push(4);
      if (typeof nul === 'string') out.push(nul.length);
      if (typeof opt === 'string') out.push(opt.length * 2);
      if (typeof s === 'string') out.push(s.length);
      if (typeof b === 'boolean') out.push(b ? 10 : 20);
      return out.length * 100 + out[out.length - 1] + out[out.length - 2];
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("kinds.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static void AssertBoth(string function, object?[] arguments, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments!)), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the string, number and boolean branches a <c>uint8[]</c> never takes,
  /// with the literal on either side, under <c>!</c> and through <c>!==</c> and <c>!=</c>, the work in an else branch.
  /// </summary>
  [TestCase(new byte[] { 1, 2 }, new byte[] { 3 }, 66.0)]
  [TestCase(new byte[0], new byte[0], 0.0)]
  [TestCase(new byte[] { 255 }, new byte[] { 0, 1 }, 12496.0)]
  public void ABranchTheTypeDecidesAgainst_TypesNothing(byte[] a, byte[] b, double expected) => AssertBoth("f", [a, b], expected);

  /// <summary>
  /// Equivalence classes: a string, a boolean, a BigInt, a function, an Array, an object and a Map are never a number, so the
  /// branches that push them type nothing; a string that may be null or undefined is tested as it runs.
  /// </summary>
  [TestCase("abc", true, "xy", "q", 613.0)]
  [TestCase("", false, null, null, 420.0)]
  [TestCase("a", true, null, "zz", 511.0)]
  public void EachKind_DecidesItsTest(string s, bool b, string? nul, string? opt, double expected) => AssertBoth("ofEachKind", [s, b, nul, opt], expected);

  /// <summary>Boundary: a test the type does not decide - a number and a string reach x - types and runs both branches.</summary>
  [Test]
  public void AnUndecidedTest_TypesBothBranches() => AssertBoth("either", [], 3.0);

}
