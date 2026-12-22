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
/// <c>C.prototype.m.call(o, …)</c> on an object other than <c>this</c> (#2616), as <c>block/lion.js</c> hashes with
/// <c>SHA1Algorithm.prototype.CreateInstance.call(new SHA1Algorithm())</c>: C's own method runs on the object, which is the call of
/// the object's method where every class it may be of has C's method. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptPrototypeCallTests {

  private const string Classes = """
    class A { m(x) { return x + 1; } n() { return this.m(10); } }
    class B extends A { m(x) { return x * 2; } }
    class C extends A { }

    """;

  private const string Source = Classes + """
    /** @param {number} x @returns {number} */
    export function f(x) { const c = new C(); return A.prototype.m.call(c, x) * 100 + A.prototype.n.call(new A()) * 10000 + A.prototype.m.call(new A(), x); }
    /** @returns {number} */
    export function missing() { const v = A.prototype.m.call(new A()); return v === v ? 1 : 0; }
    """;

  private static IrModule _module = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var imported = JavaScriptFrontend.Import("prototype.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    _module = imported.Module!;
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: an object of a class below that keeps the method, one made by new of the class whose class
  /// below replaces it, and a method with no argument past the object; node gives 110101, 110404 and 110000.
  /// </summary>
  [TestCase(0.0, 110101.0)]
  [TestCase(3.0, 110404.0)]
  [TestCase(-1.0, 110000.0)]
  public void TheMethodOfThePrototype_RunsOnTheObject(double x, double node) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_module, "f", [x])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(_compiled.Method("f").Invoke(null, [x])), Is.EqualTo(node));
  }

  /// <summary>Boundary: fewer arguments than the method has parameters leave the rest undefined, and undefined + 1 is NaN; node gives 0.</summary>
  [Test]
  public void AnArgumentLeftOut_IsUndefined() {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_module, "missing", [])), Is.EqualTo(0.0));
    Assert.That(System.Convert.ToDouble(_compiled.Method("missing").Invoke(null, [])), Is.EqualTo(0.0));
  }

  /// <summary>
  /// Error paths: an object whose class may replace the method, one made of a class that replaces it, an object of another class and a value of no class of the file are
  /// refused by name rather than calling another method than JavaScript does.
  /// </summary>
  [TestCase("function make(n) { return n > 0 ? new A() : new A(); } /** @param {number} n @returns {number} */ export function g(n) { const a = make(n); return A.prototype.m.call(a, n); }", "whose class may replace it")]
  [TestCase("/** @param {number} n @returns {number} */ export function g(n) { return A.prototype.m.call(new B(), n); }", "whose class may replace it")]
  [TestCase("class D { m(x) { return x; } } /** @param {number} n @returns {number} */ export function g(n) { return A.prototype.m.call(new D(), n); }", "which is no object of A")]
  [TestCase("/** @param {number} n @returns {number} */ export function g(n) { return A.prototype.m.call(n, n); }", "which is no object of A")]
  public void AnObjectTheMethodMayNotBeThatOf_IsRefused(string body, string message) {
    var imported = JavaScriptFrontend.Import("prototype.mjs", Classes + body + "\n");
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains(message, StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
