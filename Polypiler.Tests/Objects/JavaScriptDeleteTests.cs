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

  /// <summary>
  /// The classes of the copies: T lacks b, W has one of its own, which a delete somewhere may remove. o is a V without b, a
  /// literal with b, one without and one with it.
  /// </summary>
  private const string Copies = """
    class V { constructor(a) { this.a = a; } }
    class T { constructor() { this.a = 0; } }
    class W { constructor() { this.a = 0; this.b = 50.5; } }
    function gone(w) { delete w.b; }
    export function f() {
      const l = [new V(1), { a: 2, b: 1.5 }, { a: 4 }, { a: 5, b: 2.5 }];
      const z = new W(); gone(z);
      let r = '';
      for (let i = 0; i < 4; i++) { const o = l[i]; BODY }
      return r;
    }
    """;

  /// <summary>
  /// A copy of the keys changes only what the object it comes from has: the target keeps its own value of a key a delete
  /// removed, a store added to another object, or a pass before copied. A key that comes back counts again.
  /// </summary>
  [TestCase("if (i === 1) delete o.b; const t = new W(); Object.keys(o).forEach(k => { t[k] = o[k]; });", "1:50.5,2:50.5,4:50.5,5:2.5,", TestName = "Copy_OfAGoneKey_KeepsTheValueOfTheTarget")]
  [TestCase("if (i === 1) { delete o.b; o.b = 7.5; } const t = new W(); Object.keys(o).forEach(k => { t[k] = o[k]; });", "1:50.5,2:7.5,4:50.5,5:2.5,", TestName = "Copy_OfAKeyStoredAgain_TakesIt")]
  [TestCase("if (i === 2) l[2].b = 8.5; const t = new W(); for (const k of Object.keys(o)) t[k] = o[k];", "1:50.5,2:1.5,4:8.5,5:2.5,", TestName = "Copy_OfAKeyAddedLater_TakesItWhereItWasAdded")]
  [TestCase("const s = new T(); for (let j = 0; j < 2; j++) { Object.keys(o).forEach(k => { s[k] = o[k]; }); if (i === 1) delete l[1].b; } const t = new W(); Object.keys(s).forEach(k => { t[k] = s[k]; });",
    "1:50.5,2:1.5,4:50.5,5:2.5,", TestName = "Copy_RunAgainAfterTheDelete_KeepsWhatItTook")]
  [TestCase("if (i === 1) delete o.b; const s = new T(); Object.keys(o).forEach(k => { s[k] = o[k]; }); const t = new W(); Object.keys(s).forEach(k => { t[k] = s[k]; });",
    "1:50.5,2:50.5,4:50.5,5:2.5,", TestName = "Copy_OfACopy_LacksWhatTheFirstLacked")]
  public void ACopyOfTheKeys_ChangesOnlyWhatTheSourceHas(string body, string expected) => Agrees(Copies.Replace("BODY", body + " r += `${t.a}:${t.b},`;"), expected);

  /// <summary>
  /// A gone key stays gone in what a copy of the copy sees: the target's own b, deleted before the copy, is not marked as
  /// there or as gone by a source that lacks it.
  /// </summary>
  [Test]
  public void ACopyOfAGoneKey_LeavesThePresenceInTheTarget()
    => Agrees(Copies.Replace("BODY", "if (i === 1) delete o.b; const t = new W(); Object.keys(o).forEach(k => { t[k] = o[k]; }); const u = new W(); u.b = 77.5; Object.keys(t).forEach(k => { u[k] = t[k]; }); r += `${u.b},`;"),
      "50.5,50.5,50.5,2.5,");

  /// <summary>Equivalence class: a field declared without a value is a key from the start, which a loop lists where it stands (#2375).</summary>
  [Test]
  public void ALoopOverTheKeysOfADeclaredField_ListsIt()
    => Agrees("class C { x; y = 2; }\nexport function f() { const c = new C(); c.x = 1; let s = ''; for (const k of Object.keys(c)) s += k; return s; }", "xy");

  /// <summary>
  /// Error paths: node throws a TypeError for a delete of a key of a frozen object, so an object something deletes a key of is
  /// not taken as frozen, whoever deletes and however the key is spelled.
  /// </summary>
  [TestCase("const c = Object.freeze(new C()); delete c.b;")]
  [TestCase("const c = Object.freeze(new C()); delete c['b'];")]
  [TestCase("const c = new C(); Object.freeze(c); delete c.b;")]
  [TestCase("const c = Object.freeze(new C()); drop(c);")]
  public void ADeleteFromAFrozenObject_IsRefusedByName(string body)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", Pair + (body.Contains("drop") ? "function drop(o) { delete o.b; }\n" : "") + "export function f() { " + body + " return 1; }").Diagnostics.First().Message,
      Is.EqualTo("'Object.freeze of C' is not supported yet"));

  /// <summary>Boundary of the freeze: a constructor may delete a key of its object before it freezes it, not after.</summary>
  [Test]
  public void ADeleteInTheConstructor_CountsOnlyAfterTheFreeze() {
    const string source = "class C { constructor() { this.a = 1; this.b = 2; BODY } }\nexport function f() { const c = new C(); return `${c.a}${c.b === undefined}`; }";
    Agrees(source.Replace("BODY", "delete this.b; Object.freeze(this);"), "1true");
    Assert.That(JavaScriptFrontend.Import("m.mjs", source.Replace("BODY", "Object.freeze(this); delete this.b;")).Diagnostics.First().Message, Is.EqualTo("'Object.freeze of C' is not supported yet"));
  }

  /// <summary>Boundary: only a field a delete reaches carries the field beside it.</summary>
  [Test]
  public void OnlyAFieldADeleteReaches_HasTheFieldBesideIt() {
    var deleted = Import(Pair + "export function f() { const c = new C(); delete c.b; return `${c.a}`; }").Types.OfType<IrClassType>().Single(type => type.Name == "C");
    Assert.That(deleted.Fields.Select(field => field.Name), Is.EqualTo(new[] { "a", "b", "b$deleted" }));
    var kept = Import(Pair + "export function f() { const c = new C(); c.b = 3; return `${c.a}`; }").Types.OfType<IrClassType>().Single(type => type.Name == "C");
    Assert.That(kept.Fields.Select(field => field.Name), Is.EqualTo(new[] { "a", "b" }));
  }

  /// <summary>Boundary: a key a store adds pays for the field beside it only where a copy meets an object with a key of its own.</summary>
  [TestCase("const o = [c, { a: 4, b: 5 }][1]; const t = new T(); for (const k of Object.keys(o)) t[k] = o[k];", false)]
  [TestCase("const t = new C(); for (const k of Object.keys(c)) t[k] = c[k];", true)]
  [TestCase("", false)]
  public void AKeyAddedLater_HasTheFieldBesideItOnlyForACopyThatNeedsIt(string copy, bool expected) {
    var module = Import("class T { constructor() { this.a = 0; this.b = 0; } }\n" + Pair + "export function f() { const c = new C(); c.z = 1; " + copy + " return `${c.z}`; }");
    Assert.That(module.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Any(field => field.Name == "z$deleted"), Is.EqualTo(expected));
  }

  /// <summary>Error paths: what a delete cannot be, and the reads that would tell a gone key from one that is there.</summary>
  [TestCase(Pair + "export function f() { const c = new C(); return `${delete c.b}`; }", "'delete' is not supported yet")]
  [TestCase("export function f() { const a = [1, 2]; delete a[0]; return `${a.length}`; }", "'delete of a[0], which is no key of an object' is not supported yet")]
  [TestCase("class C { constructor() { this.a = 1; } }\nexport function f() { const c = new C(); delete c.q; return `${c.a}`; }", "'delete of the key q, which no object of C has' is not supported yet")]
  [TestCase("class C { constructor() { this.a = 1; } get g() { return 2; } }\nexport function f() { const c = new C(); delete c.g; return `${c.a}`; }", "'delete of the method or accessor g' is not supported yet")]
  [TestCase(Pair + "export function f() { const c = new C(); delete c.b; return Object.keys(c).join(','); }", "'Object.keys of c, one key of which, b, a delete may remove' is not supported yet")]
  [TestCase(Pair + "export function f() { const c = new C(); delete c.a; c.a = 5; let s = ''; for (const k of Object.keys(c)) s += k; return s; }",
    "'a loop over the keys of c that does more than copy them, one of which, a, a delete may remove' is not supported yet")]
  [TestCase(Pair + "export function f() { const c = new C(); let n = 0; Object.keys(c).forEach(k => { delete c.b; n++; }); return n; }",
    "'a loop over the keys of c that does more than copy them, one of which, b, a delete may remove' is not supported yet")]
  [TestCase(Pair + "export function f() { const c = new C(); const d = new C(); d.z = 4; return Object.keys(c).length; }", "'Object.keys of c, one key of which, z, a store adds to some of the objects' is not supported yet")]
  [TestCase(Pair + "export function f() { const c = new C(); delete c.b; return `${'b' in c}`; }", "'in on string and C' is not supported yet")]
  [TestCase(JavaScriptRecordAndClassTests.Framework + "class A extends Algorithm { constructor() { super(); const v = []; v.push({ text: 's', input: [1], expected: [2] }); v[0].key = [9]; this.tests = v; } }\n"
    + "export function f() { const a = new A(); register(a); let s = ''; for (let i = 0; i < a.tests.length; i++) { const t = a.tests[i]; Object.keys(t).forEach(key => { s += key; }); } return s; }",
    "'a loop over the keys of t that does more than copy them, one of which, key, a store adds to some of the objects' is not supported yet")]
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
