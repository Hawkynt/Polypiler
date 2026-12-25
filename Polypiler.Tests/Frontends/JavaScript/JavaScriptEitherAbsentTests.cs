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

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>x === null || x === undefined</c> and <c>x !== null &amp;&amp; x !== undefined</c> are the loose tests they amount to (#2876):
/// they take both absent values alike, so an array both reach is not refused. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptEitherAbsentTests {

  private const string Source = """
    /** @param {number} n */
    export function g(n) { let a = [1, 2]; if (n > 0) a = null; if (n > 1) a = undefined; if (a === null || a === undefined) return -1; return a.length; }
    /** @param {number} n */
    export function h(n) { let a = [1, 2]; if (n > 0) a = null; if (n > 1) a = undefined; return undefined !== a && null !== a ? a.length : -1; }
    /** @param {number} n */
    export function v(n) { let a = [1, 2]; if (n > 0) a = null; if (n > 1) a = undefined; const gone = a === undefined || a === null; return gone ? 1 : 0; }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("absent.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// The array present, null and undefined, through <c>||</c> of <c>===</c> as a condition and as a value, <c>&amp;&amp;</c> of <c>!==</c> with
  /// the literals first, in the interpreter and in C#.
  /// </summary>
  [TestCase("g", 0.0, 2.0)]
  [TestCase("g", 1.0, -1.0)]
  [TestCase("g", 2.0, -1.0)]
  [TestCase("h", 0.0, 2.0)]
  [TestCase("h", 2.0, -1.0)]
  [TestCase("v", 0.0, 0.0)]
  [TestCase("v", 1.0, 1.0)]
  [TestCase("v", 2.0, 1.0)]
  public void BothAbsentValuesTestedAlike_AreTheLooseTest(string function, double n, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, function, [n])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [n])), Is.EqualTo(expected));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }

  /// <summary>Error paths: one strict test alone, and a pair of one absent value twice or of two names, still tell them apart by name.</summary>
  [TestCase("a === null ? 1 : 0")]
  [TestCase("a === null || a === null ? 1 : 0")]
  [TestCase("a === null || b === undefined ? 1 : 0")]
  public void AStrictTestThatTellsThemApart_IsRefusedByName(string test) {
    var result = JavaScriptFrontend.Import("absent.mjs",
      "/** @param {number} n */\nexport function s(n) { let a = [1, 2]; let b = [3]; if (n > 0) { a = null; b = null; } if (n > 1) { a = undefined; b = undefined; } return " + test + "; }\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("holds both null and undefined, and the program tells them apart"));
  }

  /// <summary>
  /// Error path: the pair of a member is no loose test, which would read it once where JavaScript reads it twice - a getter runs on
  /// each read, node counts 2 - so a member both absent values reach stays refused by name.
  /// </summary>
  [Test]
  public void ThePairOfAMember_IsRefusedByName() {
    var result = JavaScriptFrontend.Import("absent.mjs", """
      let reads = 0;
      class G {
        /** @param {number} n */
        constructor(n) { this._v = [1]; if (n > 0) this._v = null; if (n > 1) this._v = undefined; }
        get v() { reads++; return this._v; }
        gone() { return this.v === null || this.v === undefined ? 1 : 0; }
      }
      /** @param {number} n */
      export function f(n) { reads = 0; const g = new G(n); return g.gone() * 10 + reads; }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'this.v' holds both null and undefined, and the program tells them apart"));
  }
}
