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
/// Arrays of BigInts JSDoc states, which the calls decide as they decide arrays of numbers (#2527), and the concatenation of
/// arrays whose elements are no numbers (#2528). The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptBigIntArrayTests {

  private const string Source = """
    /** @param {bigint[]} k @returns {bigint[]} */
    function sched(k) { const r = []; for (let i = 0; i < k.length; i++) r.push(k[i] + 1n); return r; }
    /** @param {int32} n */
    export function list(n) { const w = []; w.push(BigInt(n)); w.push(2n); const s = sched(w); return Number(s[0] + s[1]); }
    /** @param {BigInt[]} v @param {int32} a */
    function G(v, a) { v[a] = v[a] ^ 5n; }
    /** @param {int32} n */
    export function array(n) { const v = new Array(4); for (let i = 0; i < 4; i++) v[i] = BigInt(i + n); G(v, 1); return Number(v[1]); }
    /** @param {bigint[]} t @returns {int32} */
    function wrap(t) { t[0] = t[0] - 1n; return Number(t[0] & 0xffffn); }
    /** @param {int32} n */
    export function typed(n) { const t = new BigUint64Array(2); t[0] = BigInt(n); return wrap(t); }
    /** @param {int32} n */
    export function spread(n) { const k = [BigInt(n), 2n]; const w = [...k, 7n]; const e = []; const z = [...e, ...k]; return Number(w[0] + w[2]) + w.length * 10 + z.length * 100; }
    /** @param {int32} n */
    /** @param {bigint[]} k @returns {int32} */
    function count(k) { k[0] = 1n; return k.length; }
    /** @param {int32} n */
    export function both(n) { const w = []; w.push(BigInt(n)); const a = [1n, 2n]; return count(w) + count(a); }
    /** @param {int32} n */
    export function strings(n) { const a = ["x", String(n)]; const b = a.concat(["y"]); return b.join("").length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("bigints.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a list of 64-bit BigInts the stated parameter takes as a list of any BigInts,
  /// an Array, a BigUint64Array whose store below zero wraps, the spread of an Array of BigInts with an empty part, a list and an Array literal at one parameter - the literal is that list - and the
  /// concatenation of arrays of strings.
  /// </summary>
  [TestCase("list", 0, 4.0)]
  [TestCase("list", -3, 1.0)]
  [TestCase("array", 0, 4.0)]
  [TestCase("array", -3, -5.0)]
  [TestCase("typed", 0, 65535.0)]
  [TestCase("typed", 4, 3.0)]
  [TestCase("spread", 0, 237.0)]
  [TestCase("spread", -3, 234.0)]
  [TestCase("strings", 4, 3.0)]
  [TestCase("strings", -3, 4.0)]
  [TestCase("both", 5, 3.0)]
  public void BigIntArrays_AreWhatNodeGives(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: the stated parameter a list reaches is a list, and its result the list it returns.</summary>
  [Test]
  public void ParameterAListReaches_IsAList()
    => Assert.That(_imported.Module!.Functions.Single(function => function.Name == "sched").Parameters[0].Type.Kind, Is.EqualTo(IrTypeKind.List));

  /// <summary>Error path: a list and a BigUint64Array that reach one stated parameter of BigInts conflict, as arrays of numbers do.</summary>
  [Test]
  public void ListAndTypedArrayAtOneParameter_AreRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {bigint[]} k @returns {int32} */
      function count(k) { k[0] = 1n; return k.length; }
      /** @param {int32} n */
      export function f(n) { const w = []; w.push(BigInt(n)); const a = new BigUint64Array(2); return count(w) + count(a); }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }
}
