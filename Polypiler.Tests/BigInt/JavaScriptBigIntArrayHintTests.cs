using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.BigInt;

/// <summary>
/// A parameter stated <c>uint64[]</c> that a call passes an Array of wider BigInts takes those (#2628), as one of narrower numbers takes
/// wider numbers (#2428): the stated elements are a hint, as <c>hash/dstu7564.js</c> hands its state to helpers stated so. The
/// expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntArrayHintTests {

  private const string Source = """
    /** @param {uint64[]} s @returns {void} */
    function mix(s) { s[0] = s[0] ^ s[1]; }
    /** @param {number} n @returns {number} */
    export function f(n) { const t = [BigInt(n) << 70n, 3n]; mix(t); return Number(t[0] >> 60n) + Number(t[0] & 15n); }
    /** @param {number} n @returns {number} */
    export function g(n) { const t = [3n]; t.push(BigInt(n) << 64n); mix(t); return Number(t[0] >> 64n); }
    """;

  private static IrModule _module = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var imported = JavaScriptFrontend.Import("hint.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    _module = imported.Module!;
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an Array literal of BigInts past 2^64 and of 0, and a list grown just past 2^64;
  /// node's numbers.
  /// </summary>
  [TestCase("f", 0.0, 3.0)]
  [TestCase("f", 1.0, 1027.0)]
  [TestCase("f", 5.0, 5123.0)]
  [TestCase("g", 1.0, 1.0)]
  [TestCase("g", 6.0, 6.0)]
  public void WiderBigIntsPassed_AreHeld(string function, double n, double node) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_module, function, [n])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [n])), Is.EqualTo(node));
  }

  /// <summary>Error path: Numbers passed where JSDoc states BigInts are no BigInts the statement could widen to, and stay refused.</summary>
  [Test]
  public void NumbersPassed_AreRefused() {
    var imported = JavaScriptFrontend.Import("hint.mjs", "/** @param {uint64[]} s @returns {void} */\nfunction mix(s) { s[0] = s[0] ^ s[1]; }\n/** @returns {number} */\nexport function f() { const t = [1, 2]; mix(t); return t[0]; }\n");
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
