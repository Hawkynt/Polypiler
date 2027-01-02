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
/// Before, these gave the copy's value: 5001, 501 and 1 where node gives 5009, 509 and 9. Nor is it where the array may be written while the function reads it (#4845).
/// The expected values are node's.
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
  // A list passed where an array is stated, and rows that are lists where arrays are.
  [TestCase("""
    /** @param {Uint8Array} d */
    function Later(d) { return () => d[0]; }
    export function f() { const a = Later(new Uint8Array([5, 6]))(); const l = []; for (let i = 1; i < 4; ++i) l.push(i); const g = Later(l); l[0] = 9; return a * 1000 + g(); }
    """, 5009.0)]
  [TestCase("""
    /** @param {float64[][]} d */
    function Later(d) { return () => d[0][0]; }
    export function f() { const l = [[1, 2], [3]]; l[1].push(4); const g = Later(l); l[0][0] = 9; return g(); }
    """, 9.0)]
  // Rows that are lists where a typed array is among the rows passed (#3131).
  [TestCase("""
    /** @param {float64[][]} d */
    function Later(d) { return () => d[0][0]; }
    export function f() { const l = [1, 2]; l.push(3); const u = new Float64Array([4, 5]); const g = Later([u, l]); u[0] = 9; return g(); }
    """, 9.0)]
  // The closure lies in another closure, and the name it takes is a local's of neither.
  [TestCase("""
    /** @param {float64[]} d */
    function Later(d) { return () => { const inner = (k) => d[k]; return inner(0); }; }
    export function f() { const w = [0.5, 1.5]; const a = Later(w)(); const n = new Int32Array([1, 2, 3]); const g = Later(n); n[0] = 9; return a * 1000 + g(); }
    """, 509.0)]
  public void AClosureTheFunctionKeeps_SeesTheCallersLaterWrite(string source, double node) {
    var result = Import(source);
    if (result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
      return;

    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(node));
  }

  /// <summary>
  /// Error paths: the array is written while the function reads the copy - through a second parameter, through a field, by a function
  /// it calls, by an argument evaluated later - so the copy could be told from the array (#4845).
  /// Before, all but the field gave the copy's value: 1.5 and 5001 where node gives 9.5 and 5009.
  /// </summary>
  [TestCase("""
    /** @param {float64[]} d @param {Int32Array} o */
    function W(d, o) { o[0] = 9; return d[0]; }
    export function f() { const n = new Int32Array([1, 2, 3]); const a = W([0.5], new Int32Array(2)); return a + W(n, n); }
    """, 9.5, TestName = "{m}(a second parameter)")]
  [TestCase("""
    /** @param {int32[]} d @param {Uint8Array} o */
    function W(d, o) { o[0] = 9; return d[0]; }
    export function f() { const u = new Uint8Array([1, 2]); const a = W([5, 6], new Uint8Array(2)); return a * 1000 + W(u, u); }
    """, 5009.0, TestName = "{m}(a second parameter, bytes into int32)")]
  [TestCase("""
    class K {
      constructor() { this.n = new Int32Array([1, 2, 3]); }
      /** @param {float64[]} d */
      W(d) { this.n[0] = 9; return d[0]; }
      Run() { return this.W([0.5]) + this.W(this.n); }
    }
    export function f() { return new K().Run(); }
    """, 9.5, TestName = "{m}(a field)")]
  [TestCase("""
    /** @param {Int32Array} o */
    function Set(o) { o[0] = 9; }
    /** @param {float64[]} d @param {Int32Array} o */
    function W(d, o) { Set(o); return d[0]; }
    export function f() { const n = new Int32Array([1, 2, 3]); const a = W([0.5], new Int32Array(2)); return a + W(n, n); }
    """, 9.5, TestName = "{m}(a function it calls)")]
  [TestCase("""
    /** @param {Int32Array} o */
    function Set(o) { o[0] = 9; return 0; }
    /** @param {float64[]} d @param {number} k */
    function R(d, k) { return d[k]; }
    export function f() { const n = new Int32Array([1, 2, 3]); const a = R([0.5], 0); return a + R(n, Set(n)); }
    """, 9.5, TestName = "{m}(an argument evaluated later)")]
  public void AnArrayWrittenWhileTheFunctionReadsIt_IsNotCopied(string source, double node) => this.AClosureTheFunctionKeeps_SeesTheCallersLaterWrite(source, node);

  /// <summary>
  /// Happy path and boundaries: a function with no closure over its array, one whose closure has a parameter or a local of the same
  /// name of its own - called there or returned - and one whose closure names a property so still take the copy of wider numbers, in
  /// the interpreter and in C#.
  /// </summary>
  [TestCase("const twice = (d) => d * 2; return twice(s);", "Sum(w) * 1000 + Sum(n)", 4012.0, TestName = "{m}(a parameter of its own, called)")]
  [TestCase("return (d) => d * s;", "Sum(w)(2) * 1000 + Sum(n)(2)", 4012.0, TestName = "{m}(a parameter of its own, returned)")]
  [TestCase("return (k) => { const d = k * 2; return d * s; };", "Sum(w)(1) * 1000 + Sum(n)(1)", 4012.0, TestName = "{m}(a local of its own, returned)")]
  [TestCase("const o = { d: s }; return (k) => o.d * k;", "Sum(w)(2) * 1000 + Sum(n)(2)", 4012.0, TestName = "{m}(a property of the name, returned)")]
  [TestCase("const o = new Int32Array(2); o[0] = 9; return s * 2;", "Sum(w) * 1000 + Sum(n)", 4012.0, TestName = "{m}(a write to another array)")]
  [TestCase("return s * 2;", "Sum(w) * 1000 + Sum(n)", 4012.0, TestName = "{m}(no closure)")]
  public void AClosureOfItsOwnName_IsNoCapture_AndTheCopyStays(string end, string result, double node) {
    var import = Import($$"""
      /** @param {float64[]} d */
      function Sum(d) { let s = 0; for (let i = 0; i < d.length; ++i) s += d[i]; {{end}} }
      export function f() { const w = [0.5, 1.5]; const n = new Int32Array([1, 2, 3]); return {{result}}; }
      """);
    Assert.That(import.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", import.Diagnostics));
    var module = import.Module!;
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(node));
  }
}
