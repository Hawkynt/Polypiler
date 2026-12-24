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

  /// <summary>Error path: a key that is no method of an Array or a typed array is refused by name, as before.</summary>
  [Test]
  public void AKeyOfNeither_IsRefused() {
    var result = JavaScriptFrontend.Import("foo.mjs", "/** @param {uint8[]} x */\nexport function f(x) { return x.foo ? 1 : 2; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'x.foo' is not supported yet"));
  }

}
