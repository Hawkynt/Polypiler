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
/// A method a class below the object's class declares (#2619), as <c>kdf/pbkdf2.js</c> calls <c>ComputeMac</c> of the instance an
/// algorithm creates, known only as an <c>IAlgorithmInstance</c>: the object is cast to the nearest class that declares the method,
/// which dispatches below it, and the cast traps where node throws its TypeError. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptMethodBelowTests {

  private const string Source = """
    class Base { constructor() { this.k = 1; } }
    class Mid extends Base { }
    class Mac extends Mid { mac(x, y = 10) { return x * 2 + y + this.k; } }
    class Hmac extends Mac { mac(x, y = 10) { return x * 3 + y; } }
    class Alg { create() { return new Base(); } }
    class MacAlg extends Alg { create() { return new Mac(); } }
    class HmacAlg extends Alg { create() { return new Hmac(); } }
    /** @param {number} n @returns {number} */
    export function f(n) { const reg = [new Alg(), new MacAlg(), new HmacAlg()]; const m = reg[n % 3].create(); return m.mac(n); }
    /** @param {number} n @returns {number} */
    export function g(n) { const reg = [new MacAlg(), new HmacAlg()]; const m = reg[n % 2].create(); m.mac(n, 0); return m.k; }
    """;

  private static IrModule _module = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var imported = JavaScriptFrontend.Import("below.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    _module = imported.Module!;
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the method of a class two levels below, its override nearest the object, an
  /// argument left out and the result used, and one passed in full whose result is discarded.
  /// </summary>
  [TestCase("f", 1.0, 13.0)]
  [TestCase("f", 2.0, 16.0)]
  [TestCase("f", 4.0, 19.0)]
  [TestCase("g", 0.0, 1.0)]
  [TestCase("g", 1.0, 1.0)]
  public void AMethodAClassBelowDeclares_IsCalledOfTheObject(string function, double n, double node) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_module, function, [n])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [n])), Is.EqualTo(node));
  }

  /// <summary>Error path: an object of the class itself has no such method, where node throws a TypeError and the cast traps.</summary>
  [Test]
  public void AnObjectWithoutTheMethod_Traps() {
    Assert.That(() => IrInterpreter.Call(_module, "f", [3.0]), Throws.Exception);
    Assert.That(() => _compiled.Method("f").Invoke(null, [3.0]), Throws.InnerException.TypeOf<InvalidCastException>());
  }

  /// <summary>Error path: two classes below that declare the method apart from each other leave no one to call, which stays refused.</summary>
  [Test]
  public void TwoClassesBelowDeclaringIt_AreRefused() {
    var imported = JavaScriptFrontend.Import("siblings.mjs", """
      class Base { }
      class A extends Base { m() { return 1; } }
      class B extends Base { m() { return 2; } }
      class Maker { make(n) { return n > 0 ? new A() : new B(); } }
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {Base} */ const o = new Maker().make(n); return o.m(); }
      """);
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("which it does not have", StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
