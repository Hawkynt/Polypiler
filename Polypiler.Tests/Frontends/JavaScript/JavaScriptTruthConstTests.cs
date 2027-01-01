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
/// A <c>const</c> of <c>&amp;&amp;</c> or <c>||</c> read only as a condition holds the truth of its value (#2930; ECMA-262 §13.13,
/// §7.1.2), as kdf/sp800-56a.js's <c>const useHmac = salt &amp;&amp; salt.length &gt; 0</c> is. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptTruthConstTests {

  private const string Source = """
    /** @param {uint8[]} salt @param {int32} k @returns {number} */
    export function f(salt, k) {
      const useHmac = salt && salt.length > 0;
      const either = k > 3 || salt;
      let s = 0;
      if (useHmac) s += 1;
      if (!either) s += 10;
      while (useHmac && s < 5) s += 2;
      do { s += 1000; } while (!useHmac && s < 2000);
      for (; either && s < 3000;) s += 3000;
      return (useHmac ? 100 : 200) + s;
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("truth.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static void AssertBoth(string function, object?[] arguments, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments!)), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a salt of one byte, an empty one and none, beside a k that makes the
  /// <c>||</c> true by its left operand and one that leaves it to the array; every test position reads the consts.
  /// </summary>
  [TestCase(new byte[] { 1 }, 5, 4105.0)]
  [TestCase(new byte[0], 1, 5200.0)]
  [TestCase(null, 1, 2210.0)]
  [TestCase(null, 9, 5200.0)]
  public void AConstReadAsACondition_IsItsTruth(byte[]? salt, int k, double expected) => AssertBoth("f", [salt, k], expected);

  /// <summary>Boundary: a const never read is no condition, and keeps its value and its refusal.</summary>
  [Test]
  public void AConstNeverRead_KeepsItsValue() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {uint8[]} salt @returns {number} */
      export function f(salt) { const never = salt && salt.length > 0; return 7; }
      """);
    Assert.That(result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("&& on")), Is.True, string.Join("; ", result.Diagnostics));
  }

  /// <summary>Error paths: a const whose value is read - returned, passed, compared, or a let - keeps its value and its refusal.</summary>
  [TestCase("const ok = salt && salt.length > 0; return ok ? 1 : g(ok);")]
  [TestCase("const ok = salt && salt.length > 0; return ok;")]
  [TestCase("const ok = salt && salt.length > 0; return ok === true ? 1 : 0;")]
  [TestCase("let ok = salt && salt.length > 0; return ok ? 1 : 0;")]
  public void AConstReadAsAValue_IsRefused(string body) {
    var result = JavaScriptFrontend.Import("m.mjs", $$"""
      /** @param {boolean} b @returns {number} */
      function g(b) { return b ? 1 : 0; }
      /** @param {uint8[]} salt @returns {number} */
      export function f(salt) { {{body}} }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains("&& on"),
      string.Join("; ", result.Diagnostics));
  }
}
