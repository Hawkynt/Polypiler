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
/// An Array two names hold is one array (#4964): <c>null</c> or <c>undefined</c> one of them stores is an element of the other, so a test
/// for it is made rather than decided. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptSharedArrayAbsenceTests {

  private const string Clear = "/** @param {string[]} a */ function clear(a) { a.fill(null); }\n";
  private const string Field = "class S { constructor() { /** @type {string[]} */ this.a = [\"x\", \"y\", \"z\"]; } }\n";
  private const string Count = "let c = 0; for (let i = 0; i < n; ++i) if (X[i % 3] === null) { ++c; X[i % 3] = \"q\"; } return c;";

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string Source(string declared, string body) => $"{declared}\n/** @param {{int32}} n @returns {{int32}} */\nexport function f(n) {{ {body} }}";

  private static void Check(string source, int argument, double expected) {
    var module = Imported(source);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [argument])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Happy path and boundaries: a helper clears the array of a field, which is then filled again element by element.</summary>
  [TestCase(0, 0)]
  [TestCase(1, 1)]
  [TestCase(6, 3)]
  public void AHelperThatClearsAField_ClearsTheField(int n, double expected)
    => Check(Source(Clear + "class S { constructor() { /** @type {string[]} */ this.a = new Array(3); clear(this.a); } }", "const s = new S(); " + Count.Replace("X", "s.a")), n, expected);

  /// <summary>Equivalence classes: what stores the value - a store, a push, a method, a static method, a closure, a helper of a helper.</summary>
  [TestCase("function clear(a) { a.fill(null); }", "clear(s.a);", 3)]
  [TestCase("/** @param {string[]} a */ function clear(a) { for (let i = 1; i < a.length; ++i) a[i] = null; }", "clear(s.a);", 2)]
  [TestCase("/** @param {string[]} a */ function clear(a) { inner(a); }\n/** @param {string[]} b */ function inner(b) { b.fill(null); }", "clear(s.a);", 3)]
  [TestCase("class H { /** @param {string[]} a */ clear(a) { a.fill(null); } }", "new H().clear(s.a);", 3)]
  [TestCase("class H { /** @param {string[]} a */ static clear(a) { a.fill(null); } }", "H.clear(s.a);", 3)]
  [TestCase("", "const clear = (/** @type {string[]} */ a) => { a[0] = null; }; clear(s.a);", 1)]
  [TestCase("", "const b = s.a; b[1] = null;", 1)]
  [TestCase("", "const b = s.a; b.fill(null);", 3)]
  public void EveryWayToTheArrayOfAField_StoresIntoIt(string declared, string cleared, double expected)
    => Check(Source(Field + declared, $"const s = new S(); {cleared} " + Count.Replace("X", "s.a")), 6, expected);

  /// <summary>Equivalence classes: where the array lives - a local, one without JSDoc, a variable of the module, a row, a field that keeps it.</summary>
  [TestCase(Clear, "/** @type {string[]} */ const a = [\"x\", \"y\", \"z\"]; clear(a);", "a", 3)]
  [TestCase(Clear, "const a = [\"x\", \"y\", \"z\"]; clear(a);", "a", 3)]
  [TestCase(Clear + "/** @type {string[]} */ const G = [\"x\", \"y\", \"z\"];", "clear(G);", "G", 3)]
  [TestCase(Clear, "/** @type {string[][]} */ const r = [[\"x\", \"y\", \"z\"], [\"u\", \"v\", \"w\"]]; clear(r[1]);", "r[1]", 3)]
  [TestCase("class K { /** @param {string[]} x */ constructor(x) { /** @type {string[]} */ this.k = x; } Clear(i) { this.k[i] = null; } }", "/** @type {string[]} */ const a = [\"x\", \"y\", \"z\"]; new K(a).Clear(1);", "a", 1)]
  [TestCase("class K { constructor() { /** @type {string[]} */ this.k = [\"x\", \"y\", \"z\"]; } /** @returns {string[]} */ get() { return this.k; } }", "const k = new K(); const b = k.get(); b[0] = null;", "k.k", 1)]
  public void EveryHolderOfTheArray_HoldsTheValue(string declared, string cleared, string read, double expected)
    => Check(Source(declared, cleared + " " + Count.Replace("X", read)), 6, expected);

  /// <summary>Equivalence classes: the other way, an array that holds null is passed to a function or a constructor that tests its elements.</summary>
  [TestCase("/** @param {string[]} a @param {int32} i @returns {boolean} */ function has(a, i) { return a[i] !== null; }", "has(a, n)")]
  [TestCase("/** @param {string[]} a @param {int32} i @returns {boolean} */ export function has(a, i) { return a[i] !== null; }", "has(a, n)")]
  [TestCase("class K { /** @param {string[]} x */ constructor(x) { /** @type {string[]} */ this.k = x; } has(i) { return this.k[i] !== null; } }", "new K(a).has(n)")]
  public void AnArrayWithNull_IsTestedWhereItIsPassed(string declared, string call) {
    var source = Source(declared, $"/** @type {{string[]}} */ const a = [\"x\", null, \"z\"]; return {call} ? 7 : 3;");
    Check(source, 0, 7);
    Check(source, 1, 3);
  }

  /// <summary>Equivalence classes: <c>undefined</c>, a truth test, and null at two depths of an Array of Arrays.</summary>
  [TestCase("/** @param {string[]} a */ function drop(a) { a[1] = undefined; }", "drop(s.a); return s.a[n] === undefined ? 7 : 3;", 1, 7)]
  [TestCase("/** @param {string[]} a */ function drop(a) { a[1] = null; }", "drop(s.a); return !s.a[n] ? 7 : 3;", 1, 7)]
  [TestCase("/** @param {string[]} a */ function drop(a) { a[1] = null; }", "drop(s.a); return !s.a[n] ? 7 : 3;", 2, 3)]
  [TestCase("/** @param {string[][]} a */ function drop(a) { a[1][0] = null; a[2] = null; }", "/** @type {string[][]} */ const r = [[\"x\"], [\"y\"], [\"z\"]]; drop(r); const e = r[n]; return e === null ? 5 : e[0] === null ? 4 : 3;", 0, 3)]
  [TestCase("/** @param {string[][]} a */ function drop(a) { a[1][0] = null; a[2] = null; }", "/** @type {string[][]} */ const r = [[\"x\"], [\"y\"], [\"z\"]]; drop(r); const e = r[n]; return e === null ? 5 : e[0] === null ? 4 : 3;", 1, 4)]
  [TestCase("/** @param {string[][]} a */ function drop(a) { a[1][0] = null; a[2] = null; }", "/** @type {string[][]} */ const r = [[\"x\"], [\"y\"], [\"z\"]]; drop(r); const e = r[n]; return e === null ? 5 : e[0] === null ? 4 : 3;", 2, 5)]
  public void OtherAbsencesAndDepths_ReachTheArray(string declared, string body, int argument, double expected)
    => Check(Source(Field + declared, "const s = new S(); " + body), argument, expected);

  /// <summary>Boundary: an array no statement gives null, and a copy of one before null is stored into it, keep their tests decided.</summary>
  [TestCase("/** @param {string[]} a */ function put(a) { a.fill(\"z\"); }", "const s = new S(); put(s.a); return s.a[n] === null ? 1 : 0;")]
  [TestCase("", "const s = new S(); return s.a[n] === null ? 1 : 0;")]
  public void AnArrayWithoutNull_IsNotTestedForIt(string declared, string body) {
    var source = Source(Field + declared, body);
    Assert.That(IrPrinter.Print(Imported(source)), Does.Not.Contain("IsNull"));
    Check(source, 1, 0);
  }

  /// <summary>Boundary: a copy is another array.</summary>
  [TestCase(0, 27)]
  [TestCase(1, 23)]
  public void ACopy_IsAnArrayOfItsOwn(int n, double expected)
    => Check(Source("", "/** @type {string[]} */ const a = [\"x\", \"y\"]; const b = a.slice(); b[0] = null; return (a[n] === null ? 10 : 20) + (b[n] === null ? 7 : 3);"), n, expected);

  /// <summary>Error path: a member of an element that is null fails at the read, as node's TypeError does, and nowhere before.</summary>
  [Test]
  public void AMemberOfAnElementThatIsNull_FailsAtTheRead() {
    var source = Source(Field + "/** @param {string[]} a */ function drop(a) { a[1] = null; }", "const s = new S(); drop(s.a); return s.a[n].length;");
    Check(source, 2, 1);
    Assert.That(() => IrInterpreter.Call(Imported(source), "f", [1]), Throws.InstanceOf<IrTrapException>());
  }

  /// <summary>Error path: an array of strings that holds both null and undefined stays refused by name.</summary>
  [Test]
  public void NullAndUndefinedInOneArray_AreRefused() {
    var imported = JavaScriptFrontend.Import("refused.mjs", Source(Field + "/** @param {string[]} a */ function drop(a) { a[0] = null; a[1] = undefined; }", "const s = new S(); drop(s.a); return s.a[n] === null ? 1 : 0;"));
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("hold both string and null and undefined"));
  }

}
