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
/// A test of whether an array has a method, <c>src.subarray ? src.subarray(…) : Uint8Array.from(src.slice(…))</c> as
/// asymmetric/cross.js's <c>Unpack</c> asks (#3019; ECMA-262 §23.1.3, §23.2.3): the type of the array decides it, so only the branch
/// taken is lowered, and an array that may be null throws node's TypeError where it is null. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptArrayFeatureTestTests {

  private const string Source = """
    /** @param {uint8[]} src @param {int32} offset @param {int32} bytes @returns {number} */
    function unpack(src, offset, bytes) {
      const buf = src.subarray ? src.subarray(offset, offset + bytes) : Uint8Array.from(src.slice(offset, offset + bytes));
      let t = 0;
      for (let i = 0; i < buf.length; i++) t = t * 7 + buf[i];
      return t + buf.length * 1000;
    }
    /** @param {number[]} xs @returns {number} */
    function plain(xs) {
      if (xs.subarray) return -1;
      if (!xs.push) return -2;
      return xs.slice ? xs.length : -3;
    }
    /** @param {int32} k @returns {number} */
    export function run(k) {
      const a = new Uint8Array([1, 2, 3, 4, 5, k]);
      return unpack(a, 1, 3) + unpack(a.subarray(2), 0, 4) * 10 + unpack(a, k % 6, 0) * 100 + plain([k, 1]) * 1000000;
    }
    /** @param {Uint8Array|null} s @returns {number} */
    function has(s) { return s.subarray ? 1 : 0; }
    /** @param {Uint8Array|null} s @returns {number} */
    function hasIf(s) { if (!s.subarray) return 5; return 6; }
    /** @param {int32} k @returns {number} */
    export function nullable(k) { const a = k > 0 ? new Uint8Array(2) : null; return has(a) * 10 + hasIf(a); }
    function either(x) { return x.subarray ? 1 : 2; }
    /** @param {int32} k @returns {number} */
    export function kinds(k) { return either([k]) + either(new Uint8Array(1)) * 10; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("features.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Run(string name, int k, bool interpreted)
    => System.Convert.ToDouble(interpreted ? IrInterpreter.Call(_imported.Module!, name, [k]) : _compiled.Method(name).Invoke(null, [k]));

  /// <summary>
  /// Happy path, boundaries and equivalence classes: <c>subarray</c> of a typed array and of a view, a view of three bytes, of
  /// four up to the last and of none, and <c>subarray</c>, <c>push</c> and <c>slice</c> of a plain Array under <c>if</c>,
  /// <c>!</c> and <c>?:</c>.
  /// </summary>
  [TestCase(0, 2055723.0)]
  [TestCase(3, 2055753.0)]
  [TestCase(255, 2058273.0)]
  public void AFeatureTestOfAnArray_TakesTheBranchItsTypeDecides(int k, double expected) {
    Assert.That(Run("run", k, true), Is.EqualTo(expected), "interpreter");
    Assert.That(Run("run", k, false), Is.EqualTo(expected), "C#");
  }

  /// <summary>Equivalence class: a function its calls pass an Array and a typed array gets a copy for each, each test decided.</summary>
  [Test]
  public void AFeatureTestOfTwoKinds_IsDecidedPerCopy() {
    Assert.That(Run("kinds", 4, true), Is.EqualTo(12.0), "interpreter");
    Assert.That(Run("kinds", 4, false), Is.EqualTo(12.0), "C#");
  }

  /// <summary>Error path: the method of null throws node's TypeError, of <c>?:</c> and of <c>if (!…)</c> alike; an array gives 16.</summary>
  [Test]
  public void AFeatureTestOfNull_Throws() {
    Assert.That(Run("nullable", 1, true), Is.EqualTo(16.0), "interpreter");
    Assert.That(Run("nullable", 1, false), Is.EqualTo(16.0), "C#");
    Assert.That(() => Run("nullable", 0, true), Throws.Exception, "interpreter");
    Assert.That(() => Run("nullable", 0, false), Throws.Exception.With.InnerException.Message.EqualTo("Cannot read properties of null (reading 'subarray')"), "C#");
  }

  private static readonly System.Lazy<(IrModule Module, GeneratedCSharp Compiled)> _combined = new(() => Translate(Combined));

  private const string Combined = """
    function and(s) { if (s.push && s.push(3)) return 1; return 2; }
    function andOn(s, o) { if (s.subarray && s.subarray(o).length > 1) return 1; return 2; }
    function or(s) { if (s.subarray || s.push(3)) return 1; return 2; }
    function orOn(s, n) { return s.push || n > 0 ? 3 : 4; }
    function choice(s, n) { return s.push && n > 0 ? s.push(3) : s.length; }
    function both(s) { if (s.slice && !s.push) return 5; return s.push(1); }
    function dropped(s, k) { s.push ? s.push(k) : s.set([k & 7], 1); return s.length * 10 + s[1]; }
    /** @param {int32} k @returns {number} */
    export function logical(k) {
      return and(new Uint8Array(3)) + 10 * andOn(new Uint8Array(3), k) + 100 * or(new Uint8Array(3)) + 1000 * orOn(new Uint8Array(1), k)
        + 10000 * choice(new Uint8Array(4), k) + 100000 * both(new Uint8Array(1));
    }
    /** @param {int32} k @returns {number} */
    export function statement(k) { return dropped(new Uint8Array(3), k); }
    /** @param {int32} k @returns {number} */
    export function grown(k) { return dropped([1, 2], k); }
    function ends(s) { if (s.subarray) return s.subarray(1).length; return s.push(4) + 50; }
    /** @param {int32} k @returns {number} */
    export function behind(k) { return ends(new Uint8Array(k)); }
    /** @param {Uint8Array|null} s @param {int32} n @returns {number} */
    function guarded(s, n) { s.subarray ? s.fill(n) : s.push(n); if (s.subarray && n > 1) return s[0]; return 7; }
    /** @param {int32} k @returns {number} */
    export function nullableLogical(k) { return guarded(k > 0 ? new Uint8Array(2) : null, k); }
    /** @param {Uint8Array|null} s @param {int32} n @returns {number} */
    function first(s, n) { if (s.push || n > 1) return 1; return 2; }
    /** @param {int32} k @returns {number} */
    export function nullableFirst(k) { return first(k > 0 ? new Uint8Array(2) : null, k); }
    """;

  /// <summary>
  /// Equivalence classes: a test under <c>&amp;&amp;</c> and <c>||</c> leaves the operand it rules out unlowered, a <c>?:</c> whose value is
  /// dropped the arm, and an <c>if</c> that returns what stands behind it. The expected values are node's.
  /// </summary>
  [TestCase("logical", 0, 544112.0)]
  [TestCase("logical", 1, 543112.0)]
  [TestCase("logical", 2, 543122.0)]
  [TestCase("statement", 13, 35.0)]
  [TestCase("grown", 13, 32.0)]
  [TestCase("behind", 1, 0.0)]
  [TestCase("behind", 4, 3.0)]
  [TestCase("nullableLogical", 1, 7.0)]
  [TestCase("nullableLogical", 2, 2.0)]
  [TestCase("nullableFirst", 1, 2.0)]
  [TestCase("nullableFirst", 2, 1.0)]
  public void AFeatureTestUnderOthers_LowersOnlyWhatRuns(string name, int k, double expected) {
    var (module, compiled) = _combined.Value;
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, name, [k])), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(compiled.Method(name).Invoke(null, [k])), Is.EqualTo(expected), "C#");
  }

  /// <summary>Error path: under <c>&amp;&amp;</c>, <c>||</c> and in a dropped <c>?:</c> the method of null throws node's TypeError, of the name read first.</summary>
  [TestCase("nullableLogical", "Cannot read properties of null (reading 'subarray')")]
  [TestCase("nullableFirst", "Cannot read properties of null (reading 'push')")]
  public void AFeatureTestOfNullUnderOthers_Throws(string name, string message) {
    var (module, compiled) = _combined.Value;
    Assert.That(() => IrInterpreter.Call(module, name, [0]), Throws.Exception, "interpreter");
    Assert.That(() => compiled.Method(name).Invoke(null, [0]), Throws.Exception.With.InnerException.Message.EqualTo(message), "C#");
  }

  /// <summary>Error path: the method of undefined throws node's TypeError, which names undefined.</summary>
  [Test]
  public void AFeatureTestOfUndefined_NamesUndefined() {
    var (_, compiled) = Translate("""
      function has(s) { return s.subarray ? 1 : 2; }
      /** @param {int32} k @returns {number} */
      export function run(k) { return k > 0 ? has(new Uint8Array(2)) : has(); }
      """);
    Assert.That(compiled.Method("run").Invoke(null, [1]), Is.EqualTo(1.0));
    Assert.That(() => compiled.Method("run").Invoke(null, [0]), Throws.Exception.With.InnerException.Message.EqualTo("Cannot read properties of undefined (reading 'subarray')"));
  }

  /// <summary>
  /// Error path: a value that is an Array in one call and a typed array in another is refused by name for a method only one of them has,
  /// and decided for one both have.
  /// </summary>
  [TestCase("subarray", false)]
  [TestCase("push", false)]
  [TestCase("slice", true)]
  public void AFeatureTestOfAValueOfBothKinds_IsRefusedUnlessBothHaveIt(string method, bool accepted) {
    var result = JavaScriptFrontend.Import("mixed.mjs", $$"""
      /** @param {number[]} x @returns {number} */
      function f(x) { return x.{{method}} ? 1 : 2; }
      /** @returns {number} */
      export function run() { return f(new Float64Array(2)) * 10 + f([1, 2]); }
      """);
    var errors = result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message).ToList();
    if (accepted) {
      Assert.That(errors, Is.Empty);
      Assert.That(IrInterpreter.Call(result.Module!, "run", []), Is.EqualTo(11.0));
    } else
      Assert.That(errors, Has.Some.EqualTo($"'x.{method}' is not supported yet"));
  }

  private static (IrModule Module, GeneratedCSharp Compiled) Translate(string source) {
    var result = JavaScriptFrontend.Import("translated.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return (result.Module!, GeneratedCSharp.Compile(LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content, false));
  }

  /// <summary>Error path: a key that is no method of an Array or a typed array is refused by name, as before.</summary>
  [Test]
  public void AKeyOfNeither_IsRefused() {
    var result = JavaScriptFrontend.Import("foo.mjs", "/** @param {uint8[]} x */\nexport function f(x) { return x.foo ? 1 : 2; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'x.foo' is not supported yet"));
  }

}
