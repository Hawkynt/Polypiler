using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// A word that may be null passed to a parameter the function reads only under <c>ToInt32</c> (#2642) - the error pattern of
/// <c>ecc/golay.js</c>, which <c>_getErrorPattern</c> returns as null where none matches, passed to <c>OpCodes.Xor32</c> - is
/// unwrapped before it is wrapped into the parameter: after a test that rules null out it is the word, and an untested null is
/// ToInt32's 0. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNullableWordArgumentTests {

  private const string Source = """
    const Ops = {
      /** @param {int32} a @param {int32} b @returns {uint32} */
      Xor32: function(a, b) { return (a ^ b) >>> 0; },
      /** @param {int32} a @param {int32} b @returns {uint32} */
      Shl32: function(a, b) { return (a << b) >>> 0; }
    };
    class K {
      /** @param {uint32} s @returns {uint32} */
      pattern(s) { if (s === 0) return 0; for (let i = 0; i < 32; i++) { const p = Ops.Shl32(1, i); if (p === s) return p; } return null; }
      /** @param {number} s @returns {number} */
      run(s) {
        const e = this.pattern(s >>> 0);
        if (e === null) return -1;
        return Ops.Xor32(0x5A5A5A5A, e);
      }
      /** @param {number} s @returns {number} */
      loose(s) { return Ops.Xor32(0x0F, this.pattern(s >>> 0)); }
    }
    /** @param {number} s @returns {number} */
    export function f(s) { return new K().run(s); }
    /** @param {number} s @returns {number} */
    export function g(s) { return new K().loose(s); }
    """;

  private static double Run(string function, double s) {
    var imported = JavaScriptFrontend.Import("word.mjs", Source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(imported.Module!, function, [s]));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [s])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>
  /// Happy path, error path and boundaries: a pattern found and passed after the test; none found, where the test returns;
  /// the pattern 0, which is the value 0 and not null; the highest bit.
  /// </summary>
  [TestCase(1.0, 1515870811.0)]
  [TestCase(8.0, 1515870802.0)]
  [TestCase(3.0, -1.0)]
  [TestCase(0.0, 1515870810.0)]
  [TestCase(2147483648.0, 3663354458.0)]
  public void AWordATestRulesNullOutOf_IsPassedAsTheWord(double s, double node)
    => Assert.That(Run("f", s), Is.EqualTo(node));

  /// <summary>Equivalence class: a null passed untested, which ToInt32 makes 0, next to a word found.</summary>
  [TestCase(3.0, 15.0)]
  [TestCase(4.0, 11.0)]
  public void AnUntestedNull_IsToInt32sZero(double s, double node)
    => Assert.That(Run("g", s), Is.EqualTo(node));
}
