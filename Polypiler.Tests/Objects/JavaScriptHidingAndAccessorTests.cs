using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// A method a derived class declares again with another number of parameters, as <c>khazad.js</c>
/// declares <c>_crypt(block, keys)</c> over its base's <c>_crypt(block)</c>; a field declared without a
/// value, which reads <c>undefined</c>; a setter that takes another type than its getter returns, as
/// <c>mickey.js</c> copies a list into the typed array its getter reads. The expected values are node's
/// on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptHidingAndAccessorTests {

  private const string Hiding = """
    class Base { constructor() { this.v = 1; } step(a) { return a + this.v; } run(a) { return this.step(a); } }
    class Wide extends Base { step(a, b) { return a * b + this.v; } run(a) { return this.step(a, 3); } }
    class Fewer extends Base { step() { return 40; } run(a) { return this.step() + a; } }
    export function narrow(a) { return new Base().run(a); }
    export function wide(a) { return new Wide().run(a); }
    export function fewer(a) { return new Fewer().run(a); }
    """;

  private const string Fields = """
    class P {
      x;
      y = 2;
      constructor(set) { if (set) this.x = 5; }
      has() { return this.x === undefined ? 1 : 0; }
      value() { return this.x === undefined ? -1 : this.x + this.y; }
    }
    class Q { x; has() { return this.x === undefined ? 1 : 2; } set(v) { this.x = v; } }
    class S { n = 4; twice() { return this.n * 2; } }
    export function declared(set) { const p = new P(set); return p.has() * 100 + p.value(); }
    export function implicit(set) { const q = new Q(); if (set) q.set(5); return q.has() * 10 + (set ? q.x : 0); }
    export function valued() { return new S().twice(); }
    """;

  private const string Accessors = """
    class H {
      constructor() { this._key = null; }
      get key() { return this._key; }
      set key(k) { const c = new Uint8Array(k.length); for (let i = 0; i < k.length; i++) c[i] = k[i]; this._key = c; }
    }
    class Same { constructor() { this._n = 0; } get n() { return this._n; } set n(v) { this._n = v * 2; } }
    export function copied() { const h = new H(); h.key = [5, 6, 300]; return h.key[1] * 1000 + h.key[2]; }
    export function same() { const s = new Same(); s.n = 21; return s.n; }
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
  /// Happy path and equivalence classes: the base class's own objects, a class that hides the method with
  /// more parameters and one with fewer, each calling it through <c>this</c> in a method it replaces.
  /// </summary>
  [TestCase("narrow", 2.0, 3.0)]
  [TestCase("narrow", 0.0, 1.0)]
  [TestCase("wide", 2.0, 7.0)]
  [TestCase("wide", 0.0, 1.0)]
  [TestCase("fewer", 2.0, 42.0)]
  public void AMethodHiddenWithOtherParameters_RunsAsInNode(string function, double argument, double expected) => Check(Hiding, function, argument, expected);

  /// <summary>
  /// Exception: a call through the base class's method that objects of the hiding class run; the diagnostic
  /// names the call, the class and both numbers of parameters.
  /// </summary>
  [Test]
  public void ACallTheHidingClassMayRun_IsRefusedAtTheCall() {
    const string source = """
      class Base { step(a) { return a; } run(a) { return this.step(a); } }
      class Wide extends Base { step(a, b) { return a * b; } }
      export function bad() { return new Wide().run(2); }
      """;
    Assert.That(Refusal(source), Does.Contain("a call of step through Base, whose objects may be Wide, which takes 2 parameters for its 1"));
  }

  /// <summary>
  /// Boundaries of the dispatch analysis: a call through a parameter of the base class is refused where the
  /// module makes objects of the hiding class, kept where it makes none, and refused where it makes objects
  /// of a class it computes, or exports the hiding class.
  /// </summary>
  [TestCase("", "new Base()", "", true)]
  [TestCase("", "new Wide()", "", false)]
  [TestCase("", "new Base()", "function pick() { return Base; } export function other() { return new (pick())(); }", false)]
  [TestCase("export ", "new Base()", "", false)]
  public void ACallThroughAParameterOfTheBase_IsKeptOnlyWhereNoHidingObjectExists(string exported, string made, string computed, bool kept) {
    var source = $$"""
      class Base { step(a) { return a + 1; } }
      {{exported}}class Wide extends Base { step(a, b) { return a * b; } }
      /** @param {Base} b */
      function call(b) { return b.step(2); }
      export function run() { return call({{made}}); }
      {{computed}}
      """;
    if (kept)
      Check(source, "run", null, 3.0);
    else
      Assert.That(Refusal(source), Does.Contain("a call of step through Base, whose objects may be Wide"));
  }

  /// <summary>
  /// Happy path and equivalence classes: a field declared without a value reads undefined until something
  /// stores into it, in a class with a constructor and in one without, next to a field with a value.
  /// </summary>
  [TestCase("declared", 1.0, 7.0)]
  [TestCase("declared", 0.0, 99.0)]
  [TestCase("implicit", 1.0, 25.0)]
  [TestCase("implicit", 0.0, 10.0)]
  [TestCase("valued", null, 8.0)]
  public void AFieldDeclaredWithoutAValue_ReadsUndefined(string function, object? argument, double expected) => Check(Fields, function, argument, expected);

  /// <summary>Exception: a derived class without a constructor, which would pass its arguments on, declares a field.</summary>
  [Test]
  public void ADeclaredFieldOfADerivedClassWithoutAConstructor_IsRefused() {
    const string source = """
      class Q { x; has() { return this.x === undefined ? 1 : 2; } }
      class R extends Q { y; }
      export function n() { return new R().has(); }
      """;
    Assert.That(Refusal(source), Does.Contain("a declared class field in a derived class without a constructor"));
  }

  /// <summary>
  /// Happy path and equivalence classes: a setter of another type than its getter is a method of its own,
  /// which an assignment of the property calls; a setter of the getter's type stays an accessor.
  /// </summary>
  [TestCase("copied", 6044.0)]
  [TestCase("same", 42.0)]
  public void ASetterOfAnotherType_IsAMethodOfItsOwn(string function, double expected) {
    Check(Accessors, function, null, expected);
    var text = LegalizedCSharp.Emit(Import(Accessors), CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("public void set_key(int[] k)").And.Contain(".set_key(").And.Contain("public byte[] key"));
    Assert.That(text, Does.Not.Contain("set_n(").And.Contain("set {"));
  }

}
