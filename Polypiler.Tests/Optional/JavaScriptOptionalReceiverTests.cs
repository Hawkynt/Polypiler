using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// <c>toString</c> of a BigInt or a number that may be null (#2996): the receiver is unwrapped where the method is called, so the
/// text is node's where it is present and the call traps where node throws its TypeError for a method of null. A BigInt that may be
/// null counts as false where it is null or 0n, as the <c>if (!this._q) throw</c> of <c>asymmetric/dsa.js</c> tests it. The expected
/// values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptOptionalReceiverTests {

  private const string Source = """
    /** @param {BigInt} q @returns {number} */
    function bits(q) { return q.toString(2).length; }
    class K {
      constructor() { this._q = null; }
      /** @param {number} n */
      Set(n) { this._q = BigInt(n) * 1000000007n; }
      /** @returns {number} */
      Bits() { if (!this._q) throw new Error('unset'); return bits(this._q) + this._q.toString(16).length; }
    }
    /** @param {number} n */
    export function guarded(n) { const k = new K(); if (n > 0) k.Set(n); try { return String(k.Bits()); } catch (e) { return "unset"; } }
    /** @param {number} n */
    export function radix(n) {
      let x = null;
      if (n === 0) x = 0n; else if (n === 1) x = -1n; else if (n === 2) x = 18446744073709551615n; else if (n === 3) x = 18446744073709551616n;
      return n < 0 ? 'none' : x.toString(2) + ' ' + x.toString(16) + ' ' + x.toString(36);
    }
    /** @param {number} n */
    export function tested(n) { let x = null; if (n > 0) x = BigInt(n); return x === null ? 'none' : x.toString(); }
    /** @param {number} n */
    export function unguarded(n) { let x = null; if (n > 0) x = BigInt(n); return x.toString(2); }
    /** @param {number} n */
    export function number(n) { let y = null; if (n > 0) y = n; return y.toString(16); }
    /** @param {number} n */
    export function plain(n) { let y = null; if (n > 0) y = n; return y.toString(); }
    class S {
      constructor() { this._r = null; }
      /** @param {BigInt|null} value */
      set r(value) { this._r = value; }
      /** @returns {string} */
      Text() { return this._r === null ? 'none' : this._r.toString(16); }
    }
    /** @param {number} n */
    export function stored(n) { const s = new S(); s.r = n > 0 ? BigInt(n) * 255n : null; return s.Text(); }
    """;

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("receivers.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static readonly System.Lazy<IrModule> _module = new(Imported);

  private static readonly System.Lazy<GeneratedCSharp> _compiled
    = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module.Value, CSharpProfile.Default)[0].Content, false));

  private static void AssertText(string function, double n, string expected) {
    Assert.That(IrInterpreter.Call(_module.Value, function, [n]), Is.EqualTo(expected), "interpreted");
    Assert.That(_compiled.Value.Method(function).Invoke(null, [n]), Is.EqualTo(expected), "C#");
  }

  /// <summary>Happy path: a field that starts null, tested by <c>!</c> and thrown on, then written in base 2 and 16, as dsa.js does.</summary>
  [TestCase(0.0, "unset")]
  [TestCase(1.0, "38")]
  [TestCase(123456.0, "59")]
  public void AFieldTestedByNot_IsWrittenInARadix(double n, string expected) => AssertText("guarded", n, expected);

  /// <summary>Boundaries: 0n, -1n, 2^64 - 1 and 2^64 in radix 2, 16 and 36, and the branch that reads nothing.</summary>
  [TestCase(-1.0, "none")]
  [TestCase(0.0, "0 0 0")]
  [TestCase(1.0, "-1 -1 -1")]
  [TestCase(2.0, "1111111111111111111111111111111111111111111111111111111111111111 ffffffffffffffff 3w5e11264sgsf")]
  [TestCase(3.0, "10000000000000000000000000000000000000000000000000000000000000000 10000000000000000 3w5e11264sgsg")]
  public void ABigIntThatMayBeNull_IsWrittenAsNodeWritesIt(double n, string expected) => AssertText("radix", n, expected);

  /// <summary>Equivalence class: toString of no radix behind the strict test of null.</summary>
  [TestCase(0.0, "none")]
  [TestCase(7.0, "7")]
  public void ToStringOfNoRadix_BehindATestOfNull(double n, string expected) => AssertText("tested", n, expected);

  /// <summary>Error paths and equivalence classes: a BigInt and a number that may be null, with no test, trap where node throws its TypeError.</summary>
  [TestCase("unguarded", 5.0, "101", false)]
  [TestCase("unguarded", 0.0, null, true)]
  [TestCase("number", 255.0, "ff", false)]
  [TestCase("number", 0.0, null, true)]
  [TestCase("plain", 255.0, "255", false)]
  [TestCase("plain", 0.0, null, true)]
  public void AReceiverThatMayBeNull_TrapsWhereNodeThrows(string function, double n, string? expected, bool throws) {
    if (throws) {
      Assert.That(() => IrInterpreter.Call(_module.Value, function, [n]), Throws.Exception, "interpreted");
      Assert.That(() => _compiled.Value.Method(function).Invoke(null, [n]), Throws.Exception, "C#");
    } else {
      AssertText(function, n, expected!);
    }
  }

  /// <summary>Equivalence class: a setter stores a BigInt or null into a field, as dsa.js's setters of p, q and g do; Rust stores the Option itself.</summary>
  [TestCase(0.0, "none")]
  [TestCase(1.0, "ff")]
  [TestCase(4096.0, "ff000")]
  public void ASetterOfABigIntOrNull_StoresIt(double n, string expected) {
    AssertText("stored", n, expected);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(_module.Value)), Does.Contain("*self.r.borrow_mut() = value.clone();"));
  }

  /// <summary>Error path: a radix that is no literal stays refused by name.</summary>
  [Test]
  public void ARadixThatIsNoLiteral_StaysRefused() {
    var result = JavaScriptFrontend.Import("refused.mjs", "/** @param {number} n */\nexport function f(n) { let x = null; if (n > 0) x = BigInt(n); return x.toString(n); }\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a radix that is no integer literal from 2 to 36"));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = _module.Value;
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }
}
