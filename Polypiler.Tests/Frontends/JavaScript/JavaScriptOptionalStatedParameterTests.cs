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

  /// <summary>
  /// Error path: an optional parameter is null or undefined in the IR's one null, so a strict test for one of the two that the
  /// other may reach is refused instead of answered wrongly - whichever way the null gets there: as a literal, in a variable,
  /// through a function that passes its own parameter on, a method, an override or a function value.
  /// </summary>
  [TestCase("/** @param {uint8[]} [m] @returns {number} */ export function h(m) { return m === undefined ? 2 : 3; } /** @returns {number} */ export function f() { return h(null); }")]
  [TestCase("/** @param {uint8[]} [m] @returns {number} */ export function h(m) { if (m !== undefined) return 2; return 3; } /** @returns {number} */ export function f() { return h(null) + h([1]); }")]
  [TestCase("/** @param {uint8[]} [m] @returns {number} */ export function h(m) { return m === null ? 2 : 3; } /** @returns {number} */ export function f() { return h() + h([1]); }")]
  [TestCase("/** @param {uint8[]} [m] @returns {number} */ export function h(m) { return m === null ? 2 : 3; } /** @returns {number} */ export function f() { return h(undefined) + h([1]); }")]
  [TestCase("/** @param {string} [m] @returns {number} */ export function h(m) { return m === undefined ? 2 : 3; } /** @returns {number} */ export function f() { return h(null) + h(\"a\"); }")]
  [TestCase("/** @param {string} [m] @returns {number} */ export function h(m) { return m === null ? 2 : 3; } /** @returns {number} */ export function f() { return h() + h(\"a\"); }")]
  [TestCase("/** @param {uint8[]} [m] @returns {number} */ export function h(m) { return m === undefined ? 2 : 3; } /** @param {int32} k @returns {number} */ export function f(k) { const x = k > 5 ? [1] : null; return h(x); }")]
  [TestCase("/** @param {string} [m] @returns {number} */ export function h(m) { return m === undefined ? 2 : 3; } /** @param {string} [q] @returns {number} */ export function g(q) { return h(q); } /** @returns {number} */ export function f() { return g(null); }")]
  [TestCase("class C { /** @param {string} [m] @returns {number} */ h(m) { return m === undefined ? 2 : 3; } } /** @returns {number} */ export function f() { return new C().h(null); }")]
  [TestCase("class C { /** @param {string} [m] @returns {number} */ h(m) { return 1; } } class D extends C { /** @param {string} [m] @returns {number} */ h(m) { return m === undefined ? 2 : 3; } } /** @param {C} c @returns {number} */ function g(c) { return c.h(null); } /** @returns {number} */ export function f() { return g(new D()) + g(new C()); }")]
  [TestCase("/** @param {string} [m] @returns {number} */ function h(m) { return m === undefined ? 2 : 3; } /** @param {string} [m] @returns {number} */ function g(m) { return m === undefined ? 4 : 5; } /** @param {int32} k @returns {number} */ export function f(k) { const q = k > 1 ? h : g; return q(null); }")]
  public void AStrictTestTheOtherAbsentValueReaches_IsRefused(string source) => AssertTellsApart(source);

  /// <summary>Error path: typeof and the text of an optional parameter tell null from undefined as well.</summary>
  [TestCase("/** @param {string} [m] @returns {string} */ export function h(m) { return typeof m; } /** @returns {string} */ export function f() { return h(null); }")]
  [TestCase("/** @param {string} [m] @returns {string} */ export function h(m) { return \"a\" + m; } /** @returns {string} */ export function f() { return h(null) + h(); }")]
  [TestCase("/** @param {string} [m] @returns {string} */ export function h(m) { return `<${m}>`; } /** @returns {string} */ export function f() { return h(null); }")]
  [TestCase("/** @param {string} [a] @param {string} [b] @returns {number} */ export function h(a, b) { return a === b ? 1 : 0; } /** @returns {number} */ export function f() { return h(null); }")]
  public void AUseThatTellsNullFromUndefined_IsRefused(string source) => AssertTellsApart(source);

  private static void AssertTellsApart(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("null") && diagnostic.Message.Contains("undefined")), Is.True, string.Join("; ", result.Diagnostics));
  }

  /// <summary>
  /// Boundary: a test that takes both absent values alike needs not tell them apart, in either order and spelling, where the calls
  /// leave the array out, pass null and pass one of wider elements that is copied where it enters. The values are node's.
  /// </summary>
  [TestCase("if (m === null || m === undefined) return 1; return m.length + 5;", 117.0)]
  [TestCase("if (m !== undefined && m !== null) return m.length + 5; return 1;", 117.0)]
  [TestCase("if (m == null) return 1; return m.length + 5;", 117.0)]
  [TestCase("if (!m) return 1; return m.length + 5;", 117.0)]
  [TestCase("return (m ?? [1, 2, 3]).length;", 332.0)]
  public void ATestOfBothAbsentValues_TakesEither(string body, double expected) {
    var result = JavaScriptFrontend.Import("m.mjs", $$"""
      /** @param {uint8[]} [m] @returns {number} */
      export function h(m) { {{body}} }
      /** @param {int32} k @returns {number} */
      export function f(k) { return h(null) * 100 + h() * 10 + h([k, 1]); }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [3])), Is.EqualTo(expected), "interpreter");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [3])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Error path: a string of a function only the file calls that both absent values reach is refused by name, stated optional or not;
  /// its inference used to go round for ever.
  /// </summary>
  [TestCase("m", "h(null) + h()")]
  [TestCase("[m]", "h(null) + h()")]
  [TestCase("m", "h() + h(null)")]
  [TestCase("[m]", "h() + h(null)")]
  public void AStringOfAPrivateFunctionBothReach_IsRefused(string name, string calls) {
    var import = System.Threading.Tasks.Task.Run(() => JavaScriptFrontend.Import("m.mjs", $$"""
      /** @param {string} {{name}} @returns {number} */
      function h(m) { return m === undefined ? 2 : 3; }
      /** @returns {number} */
      export function f() { return {{calls}}; }
      """));
    Assert.That(import.Wait(System.TimeSpan.FromSeconds(60)), Is.True, "the inference ends");
    Assert.That(import.Result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("a call of h with 0 arguments")), Is.True, string.Join("; ", import.Result.Diagnostics));
  }

}
