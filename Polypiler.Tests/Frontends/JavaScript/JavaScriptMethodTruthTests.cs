using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>obj.method</c> as a condition (#2823), as <c>if (cipherInstance.Dispose) cipherInstance.Dispose();</c> of <c>hash/chc.js</c>
/// asks: true where the object's class has the method, false where no class from it down has the key, a TypeError of an absent
/// object. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptMethodTruthTests {

  private const string Source = """
    class Base {
      constructor() { this.gone = 0; }
      Dispose() { this.gone = this.gone + 1; }
      /** @returns {int32} */
      Twice() { if (this.Dispose) this.Dispose(); if (!this.Missing) this.Dispose(); return this.gone; }
    }
    class Derived extends Base {
      constructor() { super(); this.flag = 1; }
    }
    class Plain {
      constructor() { this.v = 1; this.Dispose = 5; }
    }
    /** @param {Base} b @returns {int32} */
    function probe(b) { return b.Dispose ? 1 : 0; }
    /** @param {int32} k @returns {int32} */
    export function f(k) {
      const d = new Derived();
      if (d.Dispose) d.Dispose();
      const p = new Plain();
      let r = d.gone * 100 + d.Twice() * 10;
      if (p.Dispose) r += p.Dispose;
      return r + k;
    }
    /** @param {int32} k @returns {int32} */
    export function g(k) {
      try {
        return probe(k > 0 ? new Base() : null);
      } catch (e) {
        return -9;
      }
    }

    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static void AssertOutcome(string function, int argument, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall(function, [argument])), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method(function), new PrototypeCall(function, [argument])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Happy path and equivalence classes: an inherited method of a variable, an own one of <c>this</c>, a negated test of a key no
  /// class has, and a field of the key, which keeps the truth of its value.
  /// </summary>
  [Test]
  public void AMethodOfTheClass_CountsAsTrue() => AssertOutcome("f", 0, "135");

  /// <summary>Error path and boundary: an object that is there has the method; null throws the TypeError a catch catches.</summary>
  [TestCase(1, "1")]
  [TestCase(0, "-9")]
  public void AnAbsentObject_Throws(int k, string expected) => AssertOutcome("g", k, expected);

  /// <summary>Error path: a key only a class below declares, which only the class of the object could tell, stays refused.</summary>
  [Test]
  public void AKeyOnlyAClassBelowHas_IsRefused() {
    var imported = JavaScriptFrontend.Import("m.mjs", "class A { constructor() { this.n = 1; } }\nclass B extends A { m() { return 2; } }\n/** @param {A} a @returns {int32} */\nfunction r(a) { return a.m ? 1 : 0; }\n/** @returns {int32} */\nexport function f() { return r(new B()) + r(new A()); }");
    Assert.That(imported.Diagnostics, Has.Some.Matches<Diagnostic>(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
  }
}
