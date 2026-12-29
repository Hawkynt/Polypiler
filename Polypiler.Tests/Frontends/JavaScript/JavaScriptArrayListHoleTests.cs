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
/// The holes of an Array of arrays (#3952), as <c>asymmetric/faest.js</c> fills its rows through a rotation, <c>kHat[(r + 3) % 4] = …</c>:
/// JavaScript grows an Array a store writes past its length, and the elements it skips read <c>undefined</c>. The import grows the
/// list with null references, which a hole is: indexing one traps, as JavaScript throws a TypeError on an element of undefined, and a
/// test, a comparison or a call sees it as undefined - never null, which no store put there. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayListHoleTests {

  private const string Source = """
    /** @param {boolean} rot @returns {number} */
    export function rotated(rot) {
      /** @type {Uint32Array[]} */
      const a = [];
      for (let r = 0; r < 4; ++r) { const rp = rot ? (r + 3) % 4 : r; a[rp] = new Uint32Array([r * 10]); }
      return a[0][0] + a[1][0] * 100 + a[3][0] * 10000 + a.length * 1000000;
    }
    /** @param {number} at @returns {number} */
    export function past(at) {
      /** @type {number[][]} */
      const a = [];
      a[0] = [1];
      a[at] = [7];
      return a.length * 10 + a[at][0];
    }
    /** @returns {Uint32Array[]} */
    function holed() {
      /** @type {Uint32Array[]} */
      const a = [];
      a[2] = new Uint32Array([5]);
      return a;
    }
    export function indexed() { const a = holed(); return a[0][0]; }
    export function strict() { const a = holed(); return a[0] === undefined ? 1 : 0; }
    export function strictNull() { const a = holed(); return a[0] === null ? 1 : 0; }
    export function loose() { const a = holed(); return a[0] == null ? 1 : 0; }
    export function truthy() { const a = holed(); return a[0] ? 1 : 0; }
    export function held() { const a = holed(); const x = a[0]; return x === undefined ? 1 : 0; }
    /** @param {Uint32Array} v @returns {number} */
    function size(v) { return v === undefined ? -1 : v.length; }
    export function passed() { const a = holed(); return size(a[0]) * 10 + size(a[2]); }
    class Rows {
      constructor() { /** @type {Uint32Array[]} */ this.rows = []; }
      /** @param {number} i */
      put(i) { this.rows[i] = new Uint32Array([i + 1]); }
    }
    export function field() { const t = new Rows(); t.put(2); t.put(0); t.put(1); return t.rows[0][0] * 100 + t.rows[1][0] * 10 + t.rows[2][0]; }
    """;

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("holes.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static void Same(string function, object[] arguments, double node) {
    var module = Imported();
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(node));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(System.Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, arguments)), Is.EqualTo(node), text);
  }

  /// <summary>Happy path and equivalence classes: rows of typed arrays stored through the rotation and in order, and a field filled out of order.</summary>
  [TestCase("rotated", true, 4002010.0)]
  [TestCase("rotated", false, 4301000.0)]
  public void RowsStoredOutOfOrder_GrowAsNodeGrowsThem(string function, bool rot, double node) => Same(function, [rot], node);

  /// <summary>Equivalence class: the Array a field holds, filled past its end.</summary>
  [Test]
  public void AFieldStoredOutOfOrder_GrowsAsNodeGrowsIt() => Same("field", [], 123.0);

  /// <summary>Boundaries: a store of an Array of numbers at the length, at the length plus one and at the length plus three.</summary>
  [TestCase(1.0, 27.0)]
  [TestCase(2.0, 37.0)]
  [TestCase(4.0, 57.0)]
  public void AStorePastTheEnd_GrowsTheListUpToIt(double at, double node) => Same("past", [at], node);

  /// <summary>
  /// A hole read where its value is used as undefined: a strict and a loose comparison, a test for truth, a variable that holds it,
  /// a call whose parameter compares it - and never as null.
  /// </summary>
  [TestCase("strict", 1.0)]
  [TestCase("strictNull", 0.0)]
  [TestCase("loose", 1.0)]
  [TestCase("truthy", 0.0)]
  [TestCase("held", 1.0)]
  [TestCase("passed", -9.0)]
  public void AHoleComparedOrPassed_IsUndefined(string function, double node) => Same(function, [], node);

  /// <summary>Error path: an element read of a hole traps, where node throws a TypeError reading an element of undefined.</summary>
  [Test]
  public void AnElementOfAHole_Traps() {
    var module = Imported();
    Assert.That(() => IrInterpreter.Call(module, "indexed", []), Throws.Exception);
    Assert.That(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false).Method("indexed").Invoke(null, []), Throws.Exception);
  }

  /// <summary>
  /// A hole reaches a parameter JSDoc states as an Array of arrays: its comparison with undefined is no constant, whether the function
  /// takes the list from one call or from two, of which one passes a list without holes, or hands it on.
  /// </summary>
  [TestCase("return missing(holes(), 0);", 1.0)]
  [TestCase("return missing(holes(), 2);", 0.0)]
  [TestCase("return missing(full(), 0) * 10 + missing(holes(), 0);", 1.0)]
  [TestCase("return missing(holes(), 0) * 10 + missing(full(), 0);", 10.0)]
  [TestCase("return handed(holes());", 1.0)]
  public void AHoleReadThroughAStatedParameter_IsUndefined(string body, double node)
    => Stated("number[][]", "[5]", body, node);

  /// <summary>Equivalence class: the same through a parameter stated as an Array of typed arrays.</summary>
  [TestCase("return missing(holes(), 0);", 1.0)]
  [TestCase("return missing(full(), 0) * 10 + missing(holes(), 0);", 1.0)]
  [TestCase("return missing(holes(), 0) * 10 + missing(full(), 0);", 10.0)]
  [TestCase("return handed(holes());", 1.0)]
  public void AHoleReadThroughAStatedParameterOfTypedArrays_IsUndefined(string body, double node)
    => Stated("Uint32Array[]", "new Uint32Array([5])", body, node);

  private static void Stated(string type, string row, string body, double node) {
    var result = JavaScriptFrontend.Import("stated.mjs", $$"""
      /** @returns {{{type}}} */
      function holes() { /** @type {{{type}}} */ const a = []; a[2] = {{row}}; return a; }
      /** @returns {{{type}}} */
      function full() { /** @type {{{type}}} */ const a = []; a.push({{row}}); return a; }
      /** @param {{{type}}} a @param {number} i @returns {number} */
      function missing(a, i) { return a[i] === undefined ? 1 : 0; }
      /** @param {{{type}}} a @returns {number} */
      function handed(a) { return missing(a, 1); }
      export function f() { {{body}} }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(node));
  }

  /// <summary>
  /// Error path: a method that skips the holes of an Array (ECMA-262 23.1.3) never runs its callback on them, which the list of the
  /// translation cannot tell from an undefined stored, so it is refused by name, for rows and for numbers alike.
  /// </summary>
  [Test]
  public void ACallbackThatSkipsHoles_IsRefused(
    [Values("a.forEach(x => { c++; })", "c = a.map(x => 1).length", "c = a.filter(x => true).length", "c = a.some(x => true) ? 1 : 0",
      "c = a.every(x => true) ? 1 : 0", "c = a.reduce((s, x) => s + 1, 0)", "c = a.reduceRight((s, x) => s + 1, 0)")] string call,
    [Values("number[][]|[5]", "Uint32Array[]|new Uint32Array(1)", "number[]|5")] string kind) {
    var parts = kind.Split('|');
    var result = JavaScriptFrontend.Import("skips.mjs", $"export function f() {{ /** @type {{{parts[0]}}} */ const a = []; a[2] = {parts[1]}; let c = 0; {call}; return c; }}");
    var errors = result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
    Assert.That(errors, Has.Count.EqualTo(1));
    Assert.That(errors[0].Code, Is.EqualTo("PLY1102"));
    Assert.That(errors[0].Message, Does.Contain("may have holes"));
  }

  /// <summary>Equivalence class: <c>findIndex</c> visits the holes, as undefined, and so stays; a list filled in order keeps every method.</summary>
  [TestCase("/** @type {number[][]} */ const a = []; a[2] = [5]; return a.findIndex(x => x === undefined);", 0.0)]
  [TestCase("/** @type {number[][]} */ const a = []; a[2] = [5]; return a.findIndex(x => x !== undefined);", 2.0)]
  [TestCase("/** @type {number[][]} */ const a = []; a[0] = [5]; let c = 0; a.forEach(x => { c += x[0]; }); return c;", 5.0)]
  [TestCase("/** @type {number[][]} */ const a = []; for (let i = 0; i < 3; i++) a[i] = [i]; let c = 0; a.forEach(x => { c += x[0]; }); return c;", 3.0)]
  public void ACallbackThatSkipsNoHole_Runs(string body, double node) {
    var result = JavaScriptFrontend.Import("visits.mjs", $"export function f() {{ {body} }}");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(node));
  }

}
