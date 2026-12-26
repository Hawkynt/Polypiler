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
/// A field of <c>this</c> a test proved present reads present behind the test (#2995), as the domain parameters of
/// <c>asymmetric/dsa.js</c> do behind <c>if (!this._p || !this._q || !this._g) throw</c>: while nothing between can write the field.
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptPresentFieldTests {

  private const string Source = """
    /** @param {BigInt} b @param {BigInt} m @returns {BigInt} */
    function mod(b, m) { return b % m; }
    class D {
      constructor() { this._p = null; this._q = null; this._n = null; this._a = null; }
      /** @param {number} n */
      Set(n) { this._p = BigInt(n) + 7n; this._q = 5n; this._n = n; this._a = [n, 1, 2]; }
      /** @returns {string} */
      Guarded() { if (!this._p || !this._q) { throw new Error('unset'); } return String(mod(this._p, this._q)); }
      /** @returns {string} */
      Nested() { if (this._p === null) return 'none'; if (this._q == null) return 'none'; { const t = this._p * 2n; return String(t + this._q); } }
      /** @returns {string} */
      Positive() { if (this._p && this._q !== null) { return String(this._p - this._q); } return 'none'; }
      /** @returns {string} */
      Logical() { return this._p !== null && this._q !== null ? String(this._p + this._q) : 'none'; }
      /** @returns {number} */
      Number() { if (this._n === null) return -1; return this._n * 2; }
      /** @returns {number} */
      Array() { if (!this._a) throw new Error('unset'); return this._a.length + this._a[0]; }
      /** @returns {string} */
      Called() { if (!this._p || !this._q) throw new Error('unset'); const k = mod(this._q, 3n); return String(this._p * k); }
    }
    export function guarded(n) { const d = new D(); if (n > 0) d.Set(n); try { return d.Guarded(); } catch (e) { return 'unset'; } }
    export function nested(n) { const d = new D(); if (n > 0) d.Set(n); return d.Nested(); }
    export function positive(n) { const d = new D(); if (n > 0) d.Set(n); return d.Positive(); }
    export function logical(n) { const d = new D(); if (n > 0) d.Set(n); return d.Logical(); }
    export function number(n) { const d = new D(); if (n > 0) d.Set(n); return String(d.Number()); }
    export function array(n) { const d = new D(); if (n > 0) d.Set(n); try { return String(d.Array()); } catch (e) { return 'unset'; } }
    export function called(n) { const d = new D(); if (n > 0) d.Set(n); try { return d.Called(); } catch (e) { return 'unset'; } }
    """;

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("fields.mjs", Source);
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

  /// <summary>
  /// Happy path, boundaries and equivalence classes: behind an || of two tests that throws, in a nested block behind two returns,
  /// in the branch of a test that holds, in the arm of ?: behind &amp;&amp;, across a call that writes no field; a BigInt, a number
  /// and an array field; each unset and set.
  /// </summary>
  [TestCase("guarded", 0.0, "unset")]
  [TestCase("guarded", 1.0, "3")]
  [TestCase("guarded", 4.0, "1")]
  [TestCase("nested", 0.0, "none")]
  [TestCase("nested", 1.0, "21")]
  [TestCase("nested", 4.0, "27")]
  [TestCase("positive", 0.0, "none")]
  [TestCase("positive", 1.0, "3")]
  [TestCase("positive", 4.0, "6")]
  [TestCase("logical", 0.0, "none")]
  [TestCase("logical", 1.0, "13")]
  [TestCase("logical", 4.0, "16")]
  [TestCase("number", 0.0, "-1")]
  [TestCase("number", 1.0, "2")]
  [TestCase("number", 4.0, "8")]
  [TestCase("array", 0.0, "unset")]
  [TestCase("array", 1.0, "4")]
  [TestCase("array", 4.0, "7")]
  [TestCase("called", 0.0, "unset")]
  [TestCase("called", 1.0, "16")]
  [TestCase("called", 4.0, "22")]
  public void AFieldATestProvedPresent_ReadsPresent(string function, double n, string expected) => AssertText(function, n, expected);

  /// <summary>
  /// Error paths: a store into the fields, or a method through <c>this</c> that writes them, between the test and the read leaves
  /// them as they are: two BigInts that may both be null stay refused by name.
  /// </summary>
  [TestCase("this._p = this._p; this._q = this._q;")]
  [TestCase("this.Reset();")]
  public void AWriteBetweenTheTestAndTheRead_LeavesTheFieldAsItIs(string between) {
    var source = $$"""
      class D {
        constructor() { this._p = null; this._q = null; }
        /** @param {number} n */
        Set(n) { this._p = BigInt(n) + 7n; this._q = 5n; }
        Reset() { this._p = null; this._q = null; }
        /** @returns {string} */
        Run() { if (!this._p || !this._q) throw new Error('unset'); {{between}} return String(this._p % this._q); }
      }
      export function f(n) { const d = new D(); if (n > 0) d.Set(n); try { return d.Run(); } catch (e) { return 'unset'; } }
      """;
    var result = JavaScriptFrontend.Import("written.mjs", source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("bigint or null as a bigint"));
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
