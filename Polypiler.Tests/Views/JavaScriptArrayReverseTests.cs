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
/// <c>reverse()</c> of an Array whose length never changes and of a typed array (#2639) - <c>[...keyBytes].reverse()</c> of
/// <c>block/lblock.js</c> - swaps the elements in place and is the array itself. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayReverseTests {

  private const string Reversed = """
    /** @param {number} n @returns {number} */
    export function f(n) {
      const k = new Array(n).fill(0); for (let i = 0; i < n; i++) k[i] = i + 1;
      const r = [...k].reverse();
      const t = new Uint8Array(3); t[0] = 1; t[1] = 2; t[2] = 3; t.reverse();
      const a = [1, 2, 3, 4]; const b = a.reverse();
      let s = 0; for (let i = 0; i < r.length; i++) s = s * 10 + r[i];
      return s * 1000 + t[0] * 100 + b[0] * 10 + a[3] + (a === b ? 0.5 : 0);
    }
    """;

  /// <summary>
  /// Happy path and boundaries (no element, one, four), and the equivalence classes of a spread copy, a typed array reversed as a
  /// statement, and a literal whose reverse is the array itself.
  /// </summary>
  [TestCase(0.0, 341.5)]
  [TestCase(1.0, 1341.5)]
  [TestCase(4.0, 4321341.5)]
  public void ReverseOfAnArray_SwapsInPlace(double n, double node) {
    var imported = JavaScriptFrontend.Import("reversed.mjs", Reversed, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [n])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [n])), Is.EqualTo(node));
  }

  /// <summary>Error path: reverse with an argument, which JavaScript ignores, is refused by name rather than guessed at.</summary>
  [Test]
  public void ReverseWithAnArgument_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("reversed.mjs", "/** @returns {number} */ export function f() { const a = [1, 2]; a.reverse(1); return a[0]; }", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a call of a.reverse"));

  /// <summary>Error path: reverse of a view, which the IR has no form for, stays refused by name.</summary>
  [Test]
  public void ReverseOfAView_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("reversed.mjs", "/** @returns {number} */ export function f() { const t = new Uint8Array(4); t[0] = 1; t.subarray(1).reverse(); return t[0]; }", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a call of t.subarray(1).reverse"));
}
