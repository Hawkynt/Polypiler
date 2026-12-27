using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// A string only <c>undefined</c> reaches besides its strings (#2505) is a string that may be null, whose null the types read as
/// <c>undefined</c>: written as text, by <c>typeof</c> and by the tests for an absent value - the property of a test vector the KAT
/// harness copies onto an HMAC instance where some vectors leave it out. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptUndefinedStringTests {

  private const string Source = """
    class H {
      constructor() { /** @type {string} */ this._h = 'MD5'; }
      set hashFunction(f) { if (!f) throw new Error('no'); this._h = f.toUpperCase(); }
      get hashFunction() { return this._h; }
    }
    function pick(i) { return i === 0 ? 'sha-1' : i === 1 ? '' : undefined; }
    /** @param {int32} i */
    export function text(i) { const s = pick(i); return 'x' + s; }
    /** @param {int32} i */
    export function tests(i) { const s = pick(i); return (s === undefined ? 1 : 0) + (s == null ? 2 : 0) + (s === null ? 4 : 0) + (!s ? 8 : 0); }
    /** @param {int32} i */
    export function kind(i) { const s = pick(i); return typeof s; }
    /** @param {int32} i */
    export function set(i) { const h = new H(); try { h.hashFunction = pick(i); } catch (e) { return 'caught'; } return h.hashFunction; }
    /** @param {string} s */
    function len(s) { return s === undefined ? -1 : s.length; }
    /** @param {int32} i */
    export function param(i) { return len(pick(i)); }
    /** @param {string} s */
    function nulled(s) { return s === null ? -1 : s.length; }
    /** @param {int32} i */
    export function nullParam(i) { return nulled(i === 0 ? 'ab' : null); }
    /** @param {int32} n */
    function twice(n) { return n << 1; }
    /** @param {int32} i */
    export function numberParam(i) { return twice(i === 0 ? 3 : undefined); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("absent.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a string, the empty string (falsy but present) and undefined, written as text,
  /// tested with <c>===</c> and <c>==</c> against undefined and null and with <c>!</c>, told by <c>typeof</c>, passed to a setter that
  /// throws for a falsy value, and passed as a parameter JSDoc states a string, which takes undefined and null besides (#2407).
  /// </summary>
  [TestCase("text", 0, "xsha-1")]
  [TestCase("text", 1, "x")]
  [TestCase("text", 2, "xundefined")]
  [TestCase("tests", 0, 0)]
  [TestCase("tests", 1, 8)]
  [TestCase("tests", 2, 11)]
  [TestCase("kind", 0, "string")]
  [TestCase("kind", 2, "undefined")]
  [TestCase("set", 0, "SHA-1")]
  [TestCase("set", 1, "caught")]
  [TestCase("set", 2, "caught")]
  [TestCase("param", 0, 5)]
  [TestCase("param", 1, 0)]
  [TestCase("param", 2, -1)]
  [TestCase("nullParam", 0, 2)]
  [TestCase("nullParam", 1, -1)]
  [TestCase("numberParam", 0, 6)]
  public void UndefinedString_IsWhatNodeSees(string function, int argument, object expected) {
    var wanted = expected is int number ? (object)(double)number : expected;
    Assert.That(Normal(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(wanted));
    Assert.That(Normal(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(wanted));
  }

  /// <summary>
  /// Equivalence class: a parameter JSDoc states a number of keeps the stated type where an argument may be undefined, which the
  /// call converts to it as the note js-stated-fraction says, instead of widening the parameter of every helper such a call reaches
  /// to a number that may be null.
  /// </summary>
  [Test]
  public void StatedNumberParameter_KeepsItsType()
    => Assert.That(_imported.Module!.Functions.Single(function => function.Name == "twice").Parameters[0].Type, Is.EqualTo(IrType.I32));

  /// <summary>Error path: pop of a list of strings that may be null, whose undefined the IR could not tell from null, stays refused by name (#2633).</summary>
  [Test]
  public void PopOfAListOfStrings_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("m.mjs", "export function f() { const a = ['x', null]; a.push('y'); return a.pop(); }").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("the value of pop of a list of string"));

  private static object? Normal(object? value) => value is string ? value : value is null ? null : (object)System.Convert.ToDouble(value);

}
