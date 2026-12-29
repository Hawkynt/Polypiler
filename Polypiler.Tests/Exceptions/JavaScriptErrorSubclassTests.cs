using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Exceptions;

/// <summary>
/// A class of the file that extends <c>Error</c> without a constructor of its own (#3677) runs the one it inherits, as
/// ECMAScript's implicit <c>constructor(...args) { super(...args); }</c> does: <c>new E()</c>, <c>new E(m)</c> and
/// <c>new E(m, { cause })</c> hand their arguments on, through a chain of such classes too, and the error is an <c>E</c> and an
/// <c>Error</c>, thrown and caught as any. The expected
/// values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptErrorSubclassTests {

  private const string Source = """
    class E extends Error { }
    class F extends E { }
    class G extends E { constructor(m) { super(m); } }
    /** @returns {number} */
    export function plain() { const e = new E(); return (e instanceof Error ? 1 : 0) + (e instanceof E ? 2 : 0) + e.message.length * 4; }
    /** @returns {string} */
    export function message() { return new E('x').message; }
    /** @returns {string} */
    export function chained() { const f = new F('y'); return `${f instanceof Error}${f instanceof E}${f instanceof F}${f.message}`; }
    /** @returns {string} */
    export function bare() { return `${new F() instanceof E}:${new F().message}:`; }
    /** @returns {string} */
    export function viaSuper() { const g = new G('z'); return `${g instanceof E}${g.message}`; }
    /** @param {number} n @returns {string} */
    export function caught(n) { try { if (n > 0) throw new F('thrown'); return 'none'; } catch (x) { return x instanceof E ? x.message : 'other'; } }
    /** @returns {string} */
    export function caused() { const e = new E('outer', { cause: new Error('inner') }); return e.cause instanceof Error ? e.cause.message : 'none'; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("errors.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundary and equivalence classes: no argument, a message, a message through two classes without a constructor,
  /// one through a class with a constructor of its own over one without, a message and <c>{ cause }</c>, and a thrown error caught;
  /// each is its class and its bases'.
  /// </summary>
  [TestCase("plain", 3.0)]
  public void AnErrorWithoutAConstructor_IsWhatNodeMakes(string function, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  [TestCase("message", "x")]
  [TestCase("chained", "truetruetruey")]
  [TestCase("bare", "true::")]
  [TestCase("viaSuper", "truez")]
  [TestCase("caused", "inner")]
  public void TheArguments_ArePassedOn(string function, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, []), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, []), Is.EqualTo(expected));
  }

  [TestCase(1.0, "thrown")]
  [TestCase(0.0, "none")]
  public void AThrownError_IsCaughtByItsBase(double n, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, "caught", [n]), Is.EqualTo(expected));
    Assert.That(_compiled.Method("caught").Invoke(null, [n]), Is.EqualTo(expected));
  }

  /// <summary>Error path: arguments other than a message and <c>{ cause }</c> are refused by name, as of <c>new Error</c>.</summary>
  [Test]
  public void OtherArguments_AreRefused_NotACrash()
    => Assert.That(JavaScriptFrontend.Import("m.mjs", "class E extends Error { }\n/** @returns {number} */\nexport function f() { return new E('x', 'y').message.length; }").Diagnostics
      .Select(diagnostic => diagnostic.Message), Has.Some.Contains("the arguments of an Error"));

}
