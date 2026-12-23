using System;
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
/// <c>a.length = n</c> of a list other than 0 (#2738, ECMA-262 §10.4.2.4): a shorter length drops elements from the end, a longer
/// one adds the elements <c>new Array(n)</c> of the list holds, and a length that is no valid array length traps where JavaScript
/// throws its RangeError. Each list is its length and its elements weighed by their places; the expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListLengthTests {

  private const string Source = """
    /** @param {number[]} a @returns {number} */
    function digest(a) { let s = a.length * 1000000; for (let i = 0; i < a.length; i++) s += a[i] * (i + 1) * (i + 1); return s; }
    class K { constructor() { /** @type {number} */ this.v = 1; } }
    class Q { constructor() { /** @type {number[]} */ this.q = [7, 8, 9]; } }
    /** @returns {number} */ export function shrink() { /** @type {number[]} */ const a = [1, 2, 3, 4]; a.push(5); a.length = 2; return digest(a); }
    /** @returns {number} */ export function grow() { /** @type {number[]} */ const a = [1, 2]; a.push(3); a.length = a.length + 2; a[3] = 4; a[4] = 9; return digest(a); }
    /** @returns {number} */ export function same() { /** @type {number[]} */ const a = [1, 2]; a.push(3); a.length = 3; return digest(a); }
    /** @returns {number} */ export function field() { const o = new Q(); o.q.push(1); const k = 1; o.q.length = k + 1; return digest(o.q); }
    /** @returns {number} */ export function objects() { const a = [new K()]; a.push(new K()); a.length = 4; return a.length * 10 + (a[3] == null ? 1 : 0); }
    /** @returns {number} */ export function texts() { const a = ["x"]; a.push("y"); a.length = 3; a[2] = "z"; return a.length * 10 + a[2].length; }
    /** @returns {number} */ export function fraction() { /** @type {number[]} */ const a = [1]; a.push(2); const n = 1.5; a.length = n; return a.length; }
    """;

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("length.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: shorter, longer and the same length; a field's list and a length computed
  /// from a variable; a list of objects grown with the null reference and one of strings grown with the empty string where JavaScript has holes.
  /// </summary>
  [TestCase("shrink", 2000009.0)]
  [TestCase("grow", 5000325.0)]
  [TestCase("same", 3000036.0)]
  [TestCase("field", 2000039.0)]
  [TestCase("objects", 41.0)]
  [TestCase("texts", 31.0)]
  public void ALengthWrite_DropsOrAddsElements(string function, double node) {
    var module = Imported();
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(node), "interpreter");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(node), "C#");
  }

  /// <summary>Error path: a length with a fraction, of which JavaScript throws its RangeError, traps.</summary>
  [Test]
  public void ALengthWithAFraction_Traps()
    => Assert.That(() => IrInterpreter.Call(Imported(), "fraction", []), Throws.InstanceOf<IrException>());
}
