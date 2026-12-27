using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// <c>delete o.k</c> as a statement (#3834): the field holds undefined from then on and the field beside it says the key is gone,
/// which a store gives back; a copy of the keys leaves it out. A read that would tell a key that is there from one that is gone
/// in another way - Object.keys as a value, <c>in</c>, a loop whose order a late key changes - is refused by name. The expected
/// values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptDeleteTests {

  private const string Pair = "class C { constructor() { this.a = 1; this.b = 2; } }\n";

  private static IrModule Import(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static void Agrees(string source, string expected) {
    var module = Import(source);
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(expected), text);
    foreach (var level in new[] { "es5", "es2022" }) {
      var profile = JavaScriptProfile.Parse(level);
      var script = LegalizedJavaScript.Emit(module, profile).Single().Content;
      Assert.That(GeneratedJavaScript.Problems(script, profile), Is.Empty, script);
    }
  }

  /// <summary>Happy path and equivalence classes: <c>o.k</c> and <c>o['k']</c>; a store gives the key back; another object keeps it.</summary>
  [TestCase(Pair + "export function f() { const c = new C(); delete c.b; const d = new C(); return `${c.a}${c.b === undefined}${d.b}`; }", "1true2")]
  [TestCase(Pair + "export function f() { const c = new C(); delete c['b']; c.b = 5; return `${c.b}`; }", "5")]
  [TestCase(Pair + "export function f() { const c = new C(); delete c.b; delete c.b; return `${c.b === undefined}`; }", "true")]
  public void ADeletedKey_ReadsUndefined(string source, string expected) => Agrees(source, expected);

  /// <summary>
  /// faest's verdict vectors: a key added to one and its public key removed; the copy into TestCase takes what is there, and the
  /// literal class of a vector without the key it removes lacks it.
  /// </summary>
  [Test]
  public void TheFaestShape_IsCopiedAsNodeCopiesIt()
    => Agrees(JavaScriptRecordAndClassTests.Framework + """
      class A extends Algorithm { constructor() { super(); const v = []; v.push({ text: 's', input: [1], expected: [2], publicKey: [5] });
        const verdict = function (text, pk) { return { text: text, input: [1], expected: [1], inverse: true, publicKey: pk }; };
        v.push(verdict('v', [6])); v.push(verdict('w', [7])); v[v.length - 1].key = [9]; delete v[v.length - 1].publicKey; this.tests = v; } }
      export function f() { const a = new A(); register(a); return a.tests.map(t => t.key === undefined ? '-' : `${t.key[0]}`).join(','); }
      """, "-,-,9");

  /// <summary>Boundary: only a field a delete reaches carries the field beside it.</summary>
  [Test]
  public void OnlyAFieldADeleteReaches_HasTheFieldBesideIt() {
    var deleted = Import(Pair + "export function f() { const c = new C(); delete c.b; return `${c.a}`; }").Types.OfType<IrClassType>().Single(type => type.Name == "C");
    Assert.That(deleted.Fields.Select(field => field.Name), Is.EqualTo(new[] { "a", "b", "b$deleted" }));
    var kept = Import(Pair + "export function f() { const c = new C(); c.b = 3; return `${c.a}`; }").Types.OfType<IrClassType>().Single(type => type.Name == "C");
    Assert.That(kept.Fields.Select(field => field.Name), Is.EqualTo(new[] { "a", "b" }));
  }

  /// <summary>Error paths: what a delete cannot be, and the reads that would tell a gone key from one that is there.</summary>
  [TestCase(Pair + "export function f() { const c = new C(); return `${delete c.b}`; }", "'delete' is not supported yet")]
  [TestCase("export function f() { const a = [1, 2]; delete a[0]; return `${a.length}`; }", "'delete of a[0], which is no key of an object' is not supported yet")]
  [TestCase("class C { constructor() { this.a = 1; } }\nexport function f() { const c = new C(); delete c.q; return `${c.a}`; }", "'delete of the key q, which no object of C has' is not supported yet")]
  [TestCase("class C { constructor() { this.a = 1; } get g() { return 2; } }\nexport function f() { const c = new C(); delete c.g; return `${c.a}`; }", "'delete of the method or accessor g' is not supported yet")]
  [TestCase(Pair + "export function f() { const c = new C(); delete c.b; return Object.keys(c).join(','); }", "'Object.keys of c as a value, a key of which a delete may remove' is not supported yet")]
  [TestCase(Pair + "export function f() { const c = new C(); delete c.b; return `${'b' in c}`; }", "'in on string and C' is not supported yet")]
  [TestCase(JavaScriptRecordAndClassTests.Framework + "class A extends Algorithm { constructor() { super(); const v = []; v.push({ text: 's', input: [1], expected: [2] }); v[0].key = [9]; this.tests = v; } }\n"
    + "export function f() { const a = new A(); register(a); let s = ''; for (let i = 0; i < a.tests.length; i++) { const t = a.tests[i]; Object.keys(t).forEach(key => { s += key; }); } return s; }",
    "'a loop over the keys of t, whose order a key added outside the constructor changes, that does more than copy them' is not supported yet")]
  [TestCase("class E extends Error { constructor(m) { super(m); this.c = 1; } }\nexport function f() { const e = new E('x'); delete e.c; return `${e.c}`; }",
    "'delete of the key c of E, a class over one of the library' is not supported yet")]
  [TestCase("/** @typedef {Object} T @property {number} a @property {number} b */\n/** @param {T} t @returns {string} r */\nexport function f(t) { delete t.a; return `${t.b}`; }",
    "'delete of the key a of an object of the @typedef T' is not supported yet")]
  [TestCase("const K = Object.freeze({ A: { a: 1, b: 2 } });\nexport function f() { const x = K.A; delete x.a; return `${x.b}`; }", "'delete of the key a of the frozen object K' is not supported yet")]
  [TestCase("class B { constructor() { this.v = 1; } }\nclass D extends B { get v() { return 2; } set v(x) { } }\nexport function f() { const b = new B(); delete b.v; return `${b.v}`; }",
    "'delete of the field v, which a derived class declares accessors over' is not supported yet")]
  [TestCase("export function f() { const r = { a: 1, b: 2 }; delete r.a; return `${r.b}`; }", "'delete of the key a of { a, b }' is not supported yet")]
  public void WhatADeleteCannotBe_IsRefusedByName(string source, string message)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", source).Diagnostics.First().Message, Is.EqualTo(message));

}
