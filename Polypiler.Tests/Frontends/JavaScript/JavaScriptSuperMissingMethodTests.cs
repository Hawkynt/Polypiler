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
/// <c>super.m(…)</c> where no class above has <c>m</c> calls <c>undefined</c> (#3691): the arguments are evaluated, then a
/// TypeError is thrown, as <c>super.ClearData()</c> of <c>stream/shrinking-generator.js</c> does. The expected values are
/// node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptSuperMissingMethodTests {

  private const string Source = """
    class Base {
      constructor() { /** @type {int32} */ this.n = 1; }
    }
    class Derived extends Base {
      constructor() { super(); /** @type {int32[]} */ this.data = [1, 2]; /** @type {int32} */ this.count = 0; }
      bump() { this.count += 5; return this.count; }
      ClearData() { this.data = []; super.ClearData(this.bump()); }
      Reset() { super.Reset(); }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const d = new Derived(); if (k > 0) { try { d.ClearData(); } catch (e) { return 100 + d.data.length * 10 + d.count; } } return d.data.length; }
    /** @param {int32} k @returns {string} */
    export function message(k) { const d = new Derived(); try { if (k > 0) d.ClearData(); else d.Reset(); } catch (e) { return e.message; } return "none"; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("supermissing.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: the call not reached, and reached after the method cleared the data, its argument
  /// evaluated first (count 5), the TypeError caught. The interpreter and the C# translation compute what node does.
  /// </summary>
  [TestCase(0, 2)]
  [TestCase(1, 105)]
  public void TheCall_EvaluatesItsArguments_ThenThrows(int argument, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, "run", [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToInt32(_compiled.Method("run").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Boundaries: one argument and none; the message is node's, one function per name of the module.</summary>
  [TestCase(1, "(intermediate value).ClearData is not a function")]
  [TestCase(0, "(intermediate value).Reset is not a function")]
  public void TheTypeError_HasNodesMessage(int argument, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, "message", [argument]), Is.EqualTo(expected));
    Assert.That(_compiled.Method("message").Invoke(null, [argument]), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error paths: a getter of the key in a class above gives a value, a class of the library above may have the method, and
  /// the value of the call is used: each is refused.
  /// </summary>
  [TestCase("class B { get M() { return 1; } } class D extends B { M2() { super.M(); } } export function f() { new D().M2(); return 1; }")]
  [TestCase("class D extends Error { M() { super.M(); } } export function f() { new D().M(); return 1; }")]
  [TestCase("class B { } class D extends B { M() { return super.M(); } } export function f() { return new D().M(); }")]
  public void TheCall_OfAMethodAboveThatMayExist_IsRefused(string source) {
    var imported = JavaScriptFrontend.Import("refused.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }

  /// <summary>
  /// The other forms of an argument: one that does nothing - null, undefined, a function, a function's name - is left out, any
  /// other is evaluated in order, and one that throws throws before the TypeError.
  /// </summary>
  [TestCase("null, undefined, void 0", "(intermediate value).q is not a function1")]
  [TestCase("() => a, function () { return 1; }", "(intermediate value).q is not a function1")]
  [TestCase("f, this, 'x', 1n", "(intermediate value).q is not a function1")]
  [TestCase("this.n, a + 1, [a], `${a}`", "(intermediate value).q is not a function1")]
  [TestCase("this.n = 8, this.n++, null", "(intermediate value).q is not a function9")]
  [TestCase("this.n = 4, this.bad(a), this.n = 5", "mine4")]
  [TestCase("-1, 1 + 2, !0, NaN, typeof a, a > 0 ? 1 : 2, { x: a }, new Uint8Array(3), new B()", "(intermediate value).q is not a function1")]
  [TestCase("a > 0 ? this.up(2) : this.up(3), this.up(a)", "(intermediate value).q is not a function4")]
  public void TheArguments_AreEvaluatedInOrder(string arguments, string expected) {
    var (interpreted, compiled) = Run($$"""
      class B { constructor() { /** @type {int32} */ this.n = 1; } }
      class D extends B {
        /** @param {int32} a @returns {int32} */
        bad(a) { if (a > 0) throw new Error("mine"); return a; }
        /** @param {int32} a @returns {int32} */
        up(a) { this.n += a; return this.n; }
        /** @param {int32} a */
        m(a) { super.q({{arguments}}); }
      }
      /** @param {int32} k @returns {string} */
      export function f(k) { const d = new D(); try { d.m(k); } catch (e) { return e.message + d.n; } return "none"; }
      """);
    Assert.That((interpreted, compiled), Is.EqualTo((expected, expected)));
  }

  /// <summary>
  /// Equivalence classes of the class above: a static method that misses in a static one, a static method above an instance
  /// call, a method that the class between has and one that no class has, and two methods that call one missing name.
  /// </summary>
  [TestCase("class B { static a() { return 1; } } class D extends B { static s() { super.s(); } m() { D.s(); } }", "s")]
  [TestCase("class B { static q() { return 1; } } class D extends B { m() { super.q(); } }", "q")]
  [TestCase("class B { } class C extends B { q() { } } class D extends C { m() { super.q(); super.r(); } }", "r")]
  [TestCase("class B { } class C extends B { q() { super.z(); } } class D extends C { m() { super.q(); } z() { super.z(); } }", "z")]
  public void TheKey_IsSoughtAmongTheMembersOfTheSameKind(string classes, string missing) {
    var (interpreted, compiled) = Run($$"""
      {{classes}}
      /** @param {int32} k @returns {string} */
      export function f(k) { try { new D().m(); } catch (e) { return e.message; } return "none"; }
      """);
    var expected = $"(intermediate value).{missing} is not a function";
    Assert.That((interpreted, compiled), Is.EqualTo((expected, expected)));
  }

  /// <summary>
  /// Error paths: what no class of the file declares may still be there, and node calls it or runs code first - a method of
  /// <c>Object.prototype</c> or, for a static call, of <c>Function.prototype</c>; a static getter; a static field, which may hold a
  /// function; and a method that other code puts on the prototype, which the class or its prototype is handed to.
  /// </summary>
  [TestCase("class D extends B { m() { super.toString(); } }")]
  [TestCase("class D extends B { m() { super.hasOwnProperty('n'); } }")]
  [TestCase("class D extends B { m() { super.valueOf(); } }")]
  [TestCase("class D extends B { m() { super.constructor(); } }")]
  [TestCase("class D extends B { static s() { super.toString(); } m() { D.s(); } }")]
  [TestCase("class D extends B { static s() { super.bind(null); } m() { D.s(); } }")]
  [TestCase("class S { static get q() { return 1; } } class D extends S { static s() { super.q(); } m() { D.s(); } }")]
  [TestCase("function g() { return 2; } B.q = g; class D extends B { static s() { super.q(); } m() { D.s(); } }")]
  [TestCase("B.q = function () { return 2; }; class D extends B { static s() { super.q(); } m() { D.s(); } }")]
  [TestCase("Object.assign(B.prototype, { q() { return 1; } }); class D extends B { m() { super.q(); } }")]
  [TestCase("const p = B.prototype; p.q = function () { return 1; }; class D extends B { m() { super.q(); } }")]
  [TestCase("class C extends B { } Object.assign(B.prototype, { q() { return 1; } }); class D extends C { m() { super.q(); } }")]
  [TestCase("Object.assign(B, { q() { return 1; } }); class D extends B { static s() { super.q(); } m() { D.s(); } }")]
  public void TheCall_OfAMemberTheFileDoesNotDeclareButNodeFinds_IsRefused(string classes) {
    var imported = JavaScriptFrontend.Import("refused.mjs", $"class B {{ constructor() {{ this.n = 1; }} }} {classes} export function f() {{ new D().m(); return 1; }}");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains("which it does not have").Or.Some.Contains("super outside a method"));
  }

  /// <summary>
  /// An argument that is no call goes into a variable: as a statement of its own Perl warns of a useless use, and rustc refuses a
  /// <c>?:</c> of two numbers (E0308).
  /// </summary>
  [Test]
  public void AnArgumentThatIsNoCall_IsNoStatementOfItsOwn() {
    var imported = JavaScriptFrontend.Import("supermissing.mjs", """
      class B { constructor() { /** @type {int32} */ this.n = 1; } }
      class D extends B {
        /** @param {int32} a @returns {int32} */
        up(a) { this.n += a; return this.n; }
        /** @param {int32} a */
        m(a) { super.q(this.n, a + 1, [a], a > 0 ? this.up(2) : this.up(3), this.up(4)); }
      }
      /** @param {int32} k */
      export function f(k) { new D().m(k); }
      """);
    var body = imported.Module!.Functions.Single(function => function.Name == "D.m").Body;
    Assert.That(body.Statements.OfType<IrExprStmt>().Select(statement => statement.Expression), Is.All.InstanceOf<IrCall>().Or.InstanceOf<IrMethodCall>());
    Assert.That(body.Statements.OfType<IrExprStmt>().Count(), Is.EqualTo(2));
  }

  private static (object? Interpreted, object? Compiled) Run(string source) {
    var imported = JavaScriptFrontend.Import("supermissing.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    return (IrInterpreter.Call(imported.Module!, "f", [1]), compiled.Method("f").Invoke(null, [1]));
  }

}
