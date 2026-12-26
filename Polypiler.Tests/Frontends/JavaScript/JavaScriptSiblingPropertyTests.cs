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
/// A property that unrelated classes below a class declare alike, read of an object of that class (#3556), as deoxys-ii's
/// instance reads <c>algorithm.SupportedKeySizes</c> of the <c>AeadAlgorithm</c> it states, which each of its two algorithm classes
/// declares: the object is tested against each declaring class in turn and read as the one it is. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSiblingPropertyTests {

  private const string Source = """
    class Base { constructor() { this.name = "b"; } }
    class A extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [1]; } }
    class B extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [2, 3]; } }
    class C extends Base { constructor() { super(); } get k() { return [4, 5, 6]; } }
    class Below extends B { constructor() { super(); this.k = [7, 8, 9, 10]; } }
    /** @param {Base} b @returns {int32} */
    function size(b) { return b.k.length; }
    /** @param {Base} b @param {int32[]} made @returns {Base} */
    function counted(b, made) { made[0]++; return b; }
    /** @returns {int32} */ export function a() { return size(new A()) * 10 + 1; }
    /** @returns {int32} */ export function b() { return size(new B()) * 10 + 1; }
    /** @returns {int32} */ export function c() { return size(new C()) * 10 + 1; }
    /** @returns {int32} */ export function below() { return size(new Below()) * 10 + 1; }
    /** @returns {int32} */ export function base() { return size(new Base()); }
    /** @returns {int32} */ export function onceA() { const made = [0]; const k = counted(new A(), made).k; return made[0] * 100 + k.length; }
    /** @returns {int32} */ export function onceC() { const made = [0]; const k = counted(new C(), made).k; return made[0] * 100 + k.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("siblings.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes in the interpreter and in C#: each of two sibling classes with a field, a third with a
  /// getter, and a class below one of them, each read as the class it is.
  /// </summary>
  [TestCase("a", 11)]
  [TestCase("b", 21)]
  [TestCase("c", 31)]
  [TestCase("below", 41)]
  public void APropertySiblingsDeclare_IsReadAsTheClassTheObjectIs(string function, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [])), Is.EqualTo(expected));
    Assert.That(Convert.ToInt32(_compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Boundary: an object expression with an effect is evaluated once, however many classes it is tested against.</summary>
  [TestCase("onceA", 101)]
  [TestCase("onceC", 103)]
  public void TheObject_IsEvaluatedOnce(string function, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [])), Is.EqualTo(expected));
    Assert.That(Convert.ToInt32(_compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Error path: an object of the base itself, which JavaScript reads undefined of, traps on the cast, as #2437 traps.</summary>
  [Test]
  public void AnObjectOfNoDeclaringClass_Traps()
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, "base", []), Throws.Exception);

  /// <summary>Error path: classes below that declare the property of two types are refused by name.</summary>
  [Test]
  public void DeclarationsOfTwoTypes_AreRefused() {
    var result = JavaScriptFrontend.Import("two.mjs", """
      class Base {}
      class A extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [1]; } }
      class B extends Base { constructor() { super(); this.k = "x"; } }
      /** @param {Base} b @returns {int32} */
      function size(b) { return b.k.length; }
      export function f() { return size(new A()) + size(new B()); }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("which the classes below declare as"));
  }

}
