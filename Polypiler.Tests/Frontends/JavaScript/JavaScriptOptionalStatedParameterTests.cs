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
/// An optional JSDoc parameter, <c>[name]</c>, without a default, of an array, a string or an object type is that type or
/// <c>undefined</c> (#2936): asymmetric/dilithium.js's exported <c>signInternal(…, externalMu)</c> states
/// <c>{uint8[]|null} [externalMu]</c>. An optional number still takes what the calls pass (#2525). The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptOptionalStatedParameterTests {

  private const string Source = """
    /**
     * @param {uint8[]} tr
     * @param {uint8[]|null} [mu] - 64 bytes, or nothing
     * @returns {uint8[]}
     */
    export function pick(tr, mu) {
      if (mu === null || mu === undefined) return tr.slice();
      return mu.slice();
    }
    /**
     * @param {string} a
     * @param {string} [b]
     * @returns {number}
     */
    export function joined(a, b) { return b === undefined ? a.length : a.length + b.length * 10; }
    export class K {
      /**
       * @param {uint8[]} seed
       * @param {uint8[]} [key]
       * @returns {number}
       */
      Gen(seed, key) { const k = key ? Array.from(key) : [9]; return seed.length * 100 + k.length * 10 + k[0]; }
    }
    /** @param {uint8[]} x @returns {number} */
    export function f(x) {
      const c = new K();
      return pick(x, null).length + pick(x).length * 10 + pick(x, [1, 2, 3]).length * 100 + joined("ab") * 1000 + joined("ab", "c") * 10000 + c.Gen(x) * 1000000 + c.Gen(x, [4, 5]) * 100000000;
    }
    /** @param {number} [k] @returns {number} */
    export function h(k) { return k === undefined ? 0 : k; }
    /** @returns {number} */
    export function number() { return h(5) + h(); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("optional.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static void AssertBoth(string function, object?[] arguments, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments!)), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Happy path and equivalence classes: an optional array passed, left out and passed as null, an optional string passed and
  /// left out, an optional array of a method passed and left out; data of two bytes and of none.
  /// </summary>
  [TestCase(new byte[] { 1, 2 }, 22619122322.0)]
  [TestCase(new byte[0], 2419122300.0)]
  public void AnOptionalArrayOrString_IsThatOrUndefined(byte[] x, double expected) => AssertBoth("f", [x], expected);

  /// <summary>Boundary: an optional number keeps taking what the calls pass.</summary>
  [Test]
  public void AnOptionalNumber_TakesWhatTheCallsPass() => AssertBoth("number", [], 5.0);

  /// <summary>Error path: a number passed for an optional array is refused.</summary>
  [Test]
  public void ANumberForAnOptionalArray_IsRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {uint8[]} [k] @returns {number} */
      export function h(k) { return k === undefined ? 0 : k.length; }
      /** @returns {number} */
      export function f() { return h(5); }
      """);
    Assert.That(result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("where uint8[] is expected")), Is.True, string.Join("; ", result.Diagnostics));
  }

}
