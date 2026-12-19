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
/// <c>Object.freeze</c> of an Array and <c>Array.from</c> of an array, a list or a typed array, as
/// <c>rijndael.js</c> writes <c>Object.freeze(KEY_SIZES)</c> and <c>get key() { return Array.from(this._key); }</c>;
/// an Array and a typed array of one array type in one place; one copy of a function for a value and
/// the same value or null; the fields the methods a constructor calls through <c>this</c> assign, as
/// <c>anubis.js</c> fills its tables in <c>this._initializeTables()</c>. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptFreezeAndFromTests {

  private const string Source = """
    const TABLE = [3, 1, 4, 1, 5];
    Object.freeze(TABLE);
    const FROZEN = Object.freeze([9, 8, 7]);
    export function frozen() { return TABLE[2] * 100 + FROZEN[0] * 10 + Object.freeze(TABLE).length; }
    export function grown() { const list = Object.freeze([]); return list.length; }
    export function copied() { const a = [1, 2, 3]; const b = Array.from(a); b[0] = 300; return a[0] * 1000 + b[0]; }
    export function typed() { const t = new Uint8Array([200, 100]); const b = Array.from(t); b[0] = b[0] + 100; return b[0] * 1000 + t[0]; }
    export function listed() { const l = []; l.push(5); l.push(6); const c = Array.from(l); c.push(7); return l.length * 10 + c.length; }
    class Holder {
      constructor(n) { this.n = n; this._key = null; this._setup(); this._setup(); }
      _setup() { this.table = n2(this.n); this._more(); }
      _more() { this.count = (this.count | 0) + 1; }
      get key() { return this._key ? Array.from(this._key) : null; }
      /** @param {uint8[]} k */
      set key(k) { const c = new Uint8Array(k.length); for (let i = 0; i < k.length; i++) c[i] = k[i]; this._key = c; }
    }
    function n2(n) { return [n, n * 2]; }
    function sum(a) { let s = 0; if (a === null) return -1; for (let i = 0; i < a.length; i++) s += a[i]; return s; }
    export function fields(n) { const h = new Holder(n); return h.table[1] * 10 + h.count; }
    export function joined() { const h = new Holder(1); h._key = Array.from(new Uint8Array([1, 2])); const p = sum(h._key); h.key = [5, 6, 7]; return p * 100 + sum(h.key); }
    export function kinds() { const t = new Uint32Array([4, 5]); const h = new Holder(1); h.key = [7]; return sum([1, 2]) * 1000 + sum(t) * 100 + sum(h.key) * 10 + sum(new Holder(2).key); }
    """;

  private static Polypiler.Core.Frontends.JavaScript.ImportResult Translate(string source) => JavaScriptFrontend.Import("m.mjs", source);

  private static IrModule Import(string source) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path and equivalence classes: a frozen Array as a statement, as a value and as a literal of a
  /// list; copies of an Array, of a typed array widened by a store, of a list that grows; fields of the
  /// methods the constructor calls, one of them twice and one through another; a place of an Array and a
  /// typed array; one copy of a function for an array, the same array or null, and a typed array.
  /// </summary>
  [TestCase("frozen", null, 495.0)]
  [TestCase("grown", null, 0.0)]
  [TestCase("copied", null, 1300.0)]
  [TestCase("typed", null, 300200.0)]
  [TestCase("listed", null, 23.0)]
  [TestCase("fields", 3.0, 62.0)]
  [TestCase("fields", 0.0, 2.0)]
  [TestCase("joined", null, 318.0)]
  [TestCase("kinds", null, 3969.0)]
  public void Value_IsWhatNodeMakesOfIt(string function, object? argument, double expected) {
    var module = Import(Source);
    object[] arguments = argument is null ? [] : [argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, arguments)), Is.EqualTo(expected), text);
  }

  /// <summary>The caveat names the deviation where an Array is frozen, and only there.</summary>
  [Test]
  public void Freeze_CarriesItsCaveat() {
    Assert.That(Translate(Source).Caveats.Select(caveat => caveat.Id), Does.Contain(JavaScriptFrontend.Frozen));
    Assert.That(Translate("export function f() { return Array.from([1]).length; }").Caveats.Select(caveat => caveat.Id), Does.Not.Contain(JavaScriptFrontend.Frozen));
  }

  /// <summary>
  /// Error paths and boundaries: a typed array, which JavaScript freezes only when empty, an object, no
  /// argument and two; Array.from of a number, of an object of a length, with a mapping function; a
  /// property a method the constructor does not call adds, and one a function inside a called method adds; slice and
  /// Array.isArray of a value that is an Array or a typed array, which tell the two apart.
  /// </summary>
  [TestCase("export function f() { return Object.freeze(new Uint8Array(2)).length; }", "Object.freeze of uint8[]")]
  [TestCase("class P { constructor() { this.x = 1; Object.freeze(this); } } export function f() { return new P().x; }", "Object.freeze of P")]
  [TestCase("export function f() { Object.freeze(); return 1; }", "Object.freeze with 0 arguments")]
  [TestCase("const A = [1]; export function f() { return Object.freeze(A, A).length; }", "Object.freeze with 2 arguments")]
  [TestCase("export function f() { return Array.from(3).length; }", "Array.from of number")]
  [TestCase("export function f() { return Array.from([1], x => x + 1).length; }", "Array.from with 2 arguments")]
  [TestCase("function g(k) { return k.slice(0).length; } export function f() { return g(Array.from(new Uint8Array([1]))) + g(new Uint8Array(1)); }", "slice of a value that is an Array or a typed array")]
  [TestCase("function g(k) { return Array.isArray(k) ? 1 : 0; } export function f() { return g(Array.from(new Uint8Array([1]))) + g(new Uint8Array(1)); }", "Array.isArray of a value that is an Array or a typed array")]
  [TestCase("class P { constructor() { this.x = 1; } later() { this.y = 2; } } export function f() { const p = new P(); p.later(); return p.y; }", "a property added outside the constructor")]
  [TestCase("class P { constructor() { this.m(); } m() { const g = () => { this.y = 2; }; g(); } } export function f() { new P(); return 1; }", "a property added outside the constructor")]
  public void Unsupported_IsRefused(string source, string message) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }
}
