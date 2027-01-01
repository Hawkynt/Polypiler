using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Sequences;

/// <summary>
/// What <c>khazad.js</c> needs beyond its classes: an array that grows through a setter, a field, the
/// result of a method or a parameter is the list it grows in; a branch a test of the kind of a value
/// decides, <c>Array.isArray(v) || ArrayBuffer.isView(v)</c> against <c>typeof v === "string"</c>; a
/// <c>const</c> of a block that shadows one outside it; a table of strings written as concatenations,
/// and the variables of the module computed from it. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptAliasScopeAndTableTests {

  private const string Aliases = """
    class Holder {
      constructor() { this._key = null; this.items = []; }
      /** @param {uint8[]} keyBytes */
      set key(keyBytes) { this._key = keyBytes; }
      /** @param {uint8[]} b */
      keep(b) { this.items = b; }
      /** @returns {uint8[]} */
      made() { return [1, 2]; }
    }
    /** @param {uint8[]} p */
    function grow(p) { p.push(8); return p.length; }
    function plain(p) { p.push(1); return p.length; }
    export function viaSetter() { const h = new Holder(); h.key = [1, 2]; h._key.push(3); return h._key.length; }
    export function viaMethod() { const h = new Holder(); h.keep([4]); h.items.push(5); return h.items.length * 10 + h.items[1]; }
    export function viaResult() { const h = new Holder(); const m = h.made(); m.push(9); return m.length * 10 + m[2]; }
    export function viaParameter() { return grow([1, 2]) * 10 + grow([3]); }
    export function viaPlainParameter() { return plain([]) * 10 + plain([5, 6]); }
    """;

  private const string Kinds = """
    function bytesOf(value) {
      let out = [];
      const isView = ArrayBuffer.isView(value);
      if (Array.isArray(value) || isView) {
        for (let i = 0; i < value.length; i++) out.push(value[i] & 255);
      } else if (typeof value === "string") {
        for (let i = 0; i < value.length; i++) out.push(value.charCodeAt(i));
      } else {
        throw new Error("array-like or string");
      }
      return out;
    }
    function viewed(t) { return ArrayBuffer.isView(t) ? 1 : 2; }
    function either(x) { return ArrayBuffer.isView(x) ? 1 : 2; }
    export function decided() { const b = bytesOf([300, 7]); return b[0] * 1000 + b[1]; }
    export function typed() { const b = bytesOf(new Uint8Array([9, 8, 7])); return b.length * 100 + b[2]; }
    export function view() { return viewed(new Uint8Array(2)) * 10 + viewed([1]); }
    export function both() { return either(new Uint8Array(1)) * 10 + either([1]); }
    """;

  private const string Scopes = """
    export function shadow() { const bytes = [1, 2]; let t = 0; for (let i = 0; i < 2; i++) { const bytes = [i, 10 * (i + 1)]; t += bytes[1]; } return t + bytes[0]; }
    export function nested(n) { let x = n; { let x = 7; n = n + x; } return n * 10 + x; }
    export function sequential() { let s = 0; { const k = 2; s += k; } { const k = 5; s += k; } return s; }
    export function sameType() { const k = 1; let s = 0; { const k = 2; s += k; } return s * 10 + k; }
    export function destructured() { const x = 1; { const { x } = { x: 2 }; } return x; }
    """;

  private const string Tables = """
    const T = ["ab" + "cd" + "e", `fg`, "h"];
    function lengths() { const r = []; for (let i = 0; i < T.length; i++) r.push(T[i].length); return r; }
    function twice(n) { return n * 2; }
    const L = lengths();
    const M = twice(L[0]) + L.length;
    export function table(i) { return L[i] * 100 + M; }
    """;

  private static ImportResult Translate(string source) => JavaScriptFrontend.Import("m.mjs", source);

  private static IrModule Import(string source) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static void Check(string source, string function, object? argument, double expected) {
    var module = Import(source);
    object[] arguments = argument is null ? [] : [argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, arguments)), Is.EqualTo(expected), text);
  }

  private static string Refusal(string source) => string.Join("; ", Translate(source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message));

  /// <summary>
  /// Happy path and equivalence classes: an array grows after it went through a setter, a method's
  /// parameter into a field, out of a method, and into a parameter JSDoc states as <c>uint8[]</c> or none does.
  /// </summary>
  [TestCase("viaSetter", 3.0)]
  [TestCase("viaMethod", 25.0)]
  [TestCase("viaResult", 39.0)]
  [TestCase("viaParameter", 32.0)]
  [TestCase("viaPlainParameter", 13.0)]
  public void AnArrayThatGrowsElsewhere_IsTheListItGrowsIn(string function, double expected) => Check(Aliases, function, null, expected);

  /// <summary>Equivalence class: a list of other elements stored into a field of stated elements makes it a list of those (#2428).</summary>
  [Test]
  public void AListOfOtherElementsIntoAStatedField_WidensIt() {
    const string source = """
      class Holder {
        constructor() { this.items = []; }
        /** @param {uint8[]} b */
        keep(b) { this.items = b; }
      }
      export function viaField() { const h = new Holder(); h.keep([4]); const l = [6]; h.items = l; h.items.push(7); return l.length; }
      """;
    Check(source, "viaField", null, 2.0);
  }

  /// <summary>
  /// Happy path, equivalence classes and boundary: the branch a test of the kind decides is the only one
  /// lowered, for an Array and a typed array; <c>ArrayBuffer.isView</c> of a typed array, of an Array, and of
  /// both, which takes one copy of the function each.
  /// </summary>
  [TestCase("decided", 44007.0)]
  [TestCase("typed", 307.0)]
  [TestCase("view", 12.0)]
  [TestCase("both", 12.0)]
  public void ABranchTheKindDecides_IsTheOneThatRuns(string function, double expected) => Check(Kinds, function, null, expected);

  /// <summary>
  /// Exceptions: one place JSDoc states that both an Array literal and a typed array reach, where the literal takes the stated
  /// shape and asks for no copy of its own (#2849), also of a function the file exports, and a call without the value.
  /// </summary>
  [TestCase("/** @param {uint8[]} a */\nfunction kind(a) { return ArrayBuffer.isView(a) ? 1 : 2; }\nexport function n() { return kind(new Uint8Array(2)) + kind([1]); }",
    "ArrayBuffer.isView of a value that is an Array or a typed array")]
  [TestCase("/** @param {uint8[]} a */\nexport function kind(a) { return ArrayBuffer.isView(a) ? 1 : 2; }\nexport function n() { return kind(new Uint8Array(2)) + kind([1]); }",
    "ArrayBuffer.isView of a value that is an Array or a typed array")]
  [TestCase("export function n() { return ArrayBuffer.isView() ? 1 : 2; }", "ArrayBuffer.isView with 0 arguments")]
  public void AnUndecidableIsView_IsRefused(string source, string message) => Assert.That(Refusal(source), Does.Contain(message));

  /// <summary>
  /// Happy path and boundaries: a <c>const</c> of a loop's block and a <c>let</c> of a block shadow the
  /// variable outside, which keeps its value, also of the same type and in a destructuring; two blocks after one another declare one name each.
  /// </summary>
  [TestCase("shadow", null, 31.0)]
  [TestCase("nested", 2.0, 92.0)]
  [TestCase("nested", 0.0, 70.0)]
  [TestCase("sequential", null, 7.0)]
  [TestCase("sameType", null, 21.0)]
  [TestCase("destructured", null, 1.0)]
  public void ADeclarationOfABlock_ShadowsTheOneOutside(string function, object? argument, double expected) => Check(Scopes, function, argument, expected);

  /// <summary>Exception: <c>let</c> declared twice in one block is no shadow; <c>var</c> in a block is the function's.</summary>
  [TestCase("export function n() { var a = 1; { var a = 2; } return a; }")]
  [TestCase("export function n() { var a = 1; var a = 2; return a; }")]
  public void ASecondDeclarationOfOneScope_IsRefused(string source) => Assert.That(Refusal(source), Does.Contain("a second declaration of a"));

  /// <summary>
  /// Happy path and equivalence classes: a table of a concatenation, a template and a literal is a constant,
  /// so the functions that read it are pure; a variable of the module reads an element and the count of a list another computed.
  /// </summary>
  [TestCase(0.0, 513.0)]
  [TestCase(2.0, 113.0)]
  public void ATableOfConcatenatedStrings_IsAConstant(double index, double expected) {
    Check(Tables, "table", index, expected);
    Assert.That(Import(Tables).Constants.Select(constant => constant.Name), Has.Member("T"));
  }

  /// <summary>Boundary: a concatenation with anything but text is no constant; a function reading it gives the value of a variable declared after it when the module loads (#2652), 3 in node.</summary>
  [Test]
  public void AConcatenationWithANumber_IsNoConstant() {
    const string source = """
      const T = ["ab" + 1, "c"];
      function first() { return T[0].length; }
      const N = first();
      export function n() { return N; }
      """;
    Assert.That(Import(source).Constants.Select(constant => constant.Name), Has.No.Member("T"));
    Check(source, "n", null, 3);
  }

}
