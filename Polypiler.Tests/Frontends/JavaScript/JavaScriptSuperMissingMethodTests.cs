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
}
