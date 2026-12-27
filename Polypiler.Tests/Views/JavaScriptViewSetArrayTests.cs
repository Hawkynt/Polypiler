using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Views;

/// <summary>
/// <c>set</c> of a typed array from an Array or a list whose elements are of its element type (#2653), as <c>aead/gift-cofb.js</c>
/// packs <c>OpCodes.Unpack32LE</c> into its output: ECMA-262 §23.2.3.26.1 stores every element converted to the element type,
/// which they are already. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptViewSetArrayTests {

  private const string Source = """
    /** @param {number} n @returns {number} */
    export function f(n) {
      const t = new Uint8Array(6);
      const a = [n & 255, 2];
      const l = []; l.push(3); l.push(n & 7);
      t.set(a, 1);
      t.set(l, 4);
      t.set(a);
      let s = 0;
      for (let i = 0; i < t.length; i++) s = s * 7 + t[i];
      return s;
    }
    /** @param {number} n @returns {number} */
    export function g(n) { const t = new Uint8Array(2); t.set([n & 255, 9], 0); return t[0] * 10 + t[1]; }
    """;

  private static double Run(string function, double n) {
    var imported = JavaScriptFrontend.Import("set.mjs", Source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, function, [n]));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [n])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path and equivalence classes: an Array of fixed length and a list at offsets, and the Array again at 0 without one.</summary>
  [TestCase(0.0, 5509.0)]
  [TestCase(5.0, 89549.0)]
  [TestCase(255.0, 4291301.0)]
  public void AnArrayAndAList_AreCopiedIn(double n, double node)
    => Assert.That(Run("f", n), Is.EqualTo(node));

  /// <summary>Boundary: a listed literal that ends at the last element.</summary>
  [TestCase(0.0, 9.0)]
  [TestCase(300.0, 449.0)]
  public void ALiteralThatFillsTheArray_IsCopiedIn(double n, double node)
    => Assert.That(Run("g", n), Is.EqualTo(node));

  /// <summary>Error path: an Array of doubles needs the conversion of each element and stays refused by name.</summary>
  [Test]
  public void AnArrayOfDoubles_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("set.mjs", "/** @returns {number} */\nexport function h() { const t = new Uint8Array(2); t.set([1.5, 2]); return t[0]; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("set of float64[] into uint8[]"));
}
