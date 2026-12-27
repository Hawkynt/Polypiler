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
/// A copy at a call - of wider numbers (#2519), of a typed array into a list (#2431) - is not taken of a parameter a closure of the
/// function keeps (#3787): the closure runs after the call and reads what the caller writes into its array then, which a copy misses.
/// Before, these gave the copy's value: 5001, 501 and 1 where node gives 5009, 509 and 9. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptKeptClosureCopyTests {

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("kept.mjs", source);

  /// <summary>
  /// Error paths, one per way the closure is kept - returned, returned by a function the array is handed on to, stored into a field -
  /// and two equivalence classes of the copy, a Uint8Array where int32[] is stated and an Int32Array where float64[] is: the call is
  /// refused, or the translation gives node's value.
  /// </summary>
  [TestCase("""
    /** @param {int32[]} d */
    function Later(d) { return () => d[0]; }
    export function f() { const w = [5, 6]; const a = Later(w)(); const u = new Uint8Array([1, 2, 3]); const g = Later(u); u[0] = 9; return a * 1000 + g(); }
    """, 5009.0)]
  [TestCase("""
    /** @param {float64[]} d */
    function Later(d) { return () => d[0]; }
    /** @param {float64[]} d */
    function Via(d) { return Later(d); }
    export function f() { const w = [0.5, 1.5]; const a = Via(w)(); const n = new Int32Array([1, 2, 3]); const g = Via(n); n[0] = 9; return a * 1000 + g(); }
    """, 509.0)]
  [TestCase("""
    class Box { constructor() { /** @type {function(): number} */ this.get = () => 0; } }
    /** @param {Box} box @param {float64[]} d */
    function Keep(box, d) { box.get = () => d[0]; return d.length; }
    export function f() { const box = new Box(); const w = [0.5, 1.5]; Keep(box, w); const n = new Int32Array([1, 2, 3]); Keep(box, n); n[0] = 9; return box.get(); }
    """, 9.0)]
  public void AClosureTheFunctionKeeps_SeesTheCallersLaterWrite(string source, double node) {
    var result = Import(source);
    if (result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
      return;

    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(node));
  }

  /// <summary>
  /// Happy path and boundary: a function with no closure over its array, and one whose closure has a parameter of the same name of
  /// its own, still takes the copy of wider numbers, in the interpreter and in C# (node gives 4012).
  /// </summary>
  [Test]
  public void AClosureOfItsOwnName_IsNoCapture_AndTheCopyStays() {
    var result = Import("""
      /** @param {float64[]} d */
      function Sum(d) { let s = 0; for (let i = 0; i < d.length; ++i) s += d[i]; const twice = (d) => d * 2; return twice(s); }
      export function f() { const w = [0.5, 1.5]; const n = new Int32Array([1, 2, 3]); return Sum(w) * 1000 + Sum(n); }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var module = result.Module!;
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(4012));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(4012));
  }
}
