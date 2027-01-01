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
/// The JSDoc of a function declaration inside a function says what an array holds whose elements no call and no store decides
/// (#2916): the <c>evalEvenStrategy(Echall, [], …)</c> of asymmetric/sqisign.js, whose <c>@param {XzPoint[]} points</c> took the
/// <c>float64[]</c> of the empty literal before and was refused. Whatever a call does decide comes before the comment. The
/// expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNestedStatedParameterTests {

  private const string Source = """
    class P { constructor(x) { this.x = x; } }
    /** @param {P} p @returns {P} doubled */
    function twice(p) { return new P(p.x * 2); }
    class Q {
      /** @param {P[]} points @returns {int32} count */
      count(points) { return points.length; }
    }
    /** @param {int32} k @returns {number} result */
    export function f(k) {
      /** @param {P[]} points @returns {number} sum */
      function scale(points) { let s = 0; for (let i = 0; i < points.length; ++i) { points[i] = twice(points[i]); s += points[i].x; } return s + points.length; }
      /** @param {P[]} points @returns {number} grown */
      function grow(points) { points.push(new P(k)); return points.length * 10 + points[0].x; }
      /** @param {string[]} names @returns {int32} count */
      function words(names) { return names.length; }
      return scale([]) * 100000 + scale([new P(k)]) * 1000 + grow([]) * 10 + words([]) + new Q().count([]);
    }
    """;

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("nested.mjs", source);

  private static IrModule Imported() {
    var result = Import(Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an empty literal and one of an element where a nested function states an array
  /// of a class - read for its elements, stored into, pushed into - one where it states an array of strings, and one where a method
  /// states an array of a class, in the interpreter and in C#.
  /// </summary>
  [TestCase(3, 7130.0)]
  [TestCase(0, 1100.0)]
  public void AnEmptyLiteral_WhereANestedFunctionStatesAnArray_IsAnEmptyOneOfIt(int k, double node) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [k])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [k])), Is.EqualTo(node));
  }

  /// <summary>
  /// Equivalence class: a list the file makes by pushes, passed on where a nested function states <c>uint8[]</c>, takes the rules a
  /// call of a function of the file does - the stated Array a list, the stated bytes a hint - as the <c>decodeSignature(signedMessage)</c>
  /// of asymmetric/sqisign.js does (node gives 41032 and 41002).
  /// </summary>
  [TestCase(3, 41032.0)]
  [TestCase(0, 41002.0)]
  public void AListPassedOn_WhereANestedFunctionStatesAnArray_IsTheList(int k, double node) {
    var result = Import("""
      /** @param {uint8[]} data @returns {number} r */
      function outer(data) {
        /** @param {uint8[]} bytes @returns {number} first */
        function head(bytes) { return bytes[0] * 10 + bytes.length; }
        return head(data);
      }
      /** @param {int32} k @returns {number} result */
      export function f(k) { const sm = []; sm.push(k); sm.push(2); return outer(sm) + outer([4]) * 1000; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var module = result.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [k])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [k])), Is.EqualTo(node));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }

  /// <summary>
  /// Equivalence classes of what decides the elements: an empty list pushed into later, rows of rows, strings and bytes handed on to
  /// a function that states them, a stated integer of 64 bits, an array the function stores wider numbers into than the comment says,
  /// an empty array or null, and a function without a comment that shares the signature.
  /// </summary>
  [TestCase("/** @param {P[]} a @returns {number} r */ function g(a) { let s = 0; for (const p of a) s += twice(p).x; return s; }", "const l = []; const e = g(l); l.push(new P(k)); return e * 10 + g(l);", 6.0)]
  [TestCase("/** @param {P[][]} a @returns {number} r */ function g(a) { let s = 0; for (const r of a) for (const p of r) s += twice(p).x; return s + a.length; }", "return g([]) * 10 + g([[]]) + k;", 4.0)]
  [TestCase("/** @param {string[]} a @returns {number} r */ function g(a) { let s = 1; for (const p of a) s += p.length; return s; }", "return g([]) * 10 + k;", 13.0)]
  [TestCase("/** @param {uint8[]} a @returns {number} r */ function g(a) { return sum(a) + 1; }", "return g([]) * 10 + k;", 13.0)]
  [TestCase("/** @param {uint64[]} a @returns {number} r */ function g(a) { let s = 1n; for (const x of a) s += x; return Number(s); }", "return g([]) + k;", 4.0)]
  [TestCase("/** @param {uint8[]} a @returns {number} r */ function g(a) { a.push(k * 300); return a[0]; }", "return g([]);", 900.0)]
  [TestCase("/** @param {P[]} a @returns {number} r */ function g(a) { return a === null ? 7 : a.length; }", "return g(k % 2 ? null : []) * 10 + k;", 73.0)]
  [TestCase("/** @param {P[]} a @returns {number} r */ function g(a) { return a.length; }\nfunction h(a) { return a.length + 1; }", "const p = k % 2 ? g : h; return p([]) + k;", 3.0)]
  public void AnArrayNothingElseDecides_HoldsWhatTheCommentSays(string nested, string body, double node) => AssertOf3(nested, body, node);

  /// <summary>
  /// A call decides before the comment, which is no contract of a nested function: sums past 32 bits and fractions for a stated
  /// integer that is only coerced, undefined for a string, a number for a truth value, another class, and numbers for an array of a
  /// class. Taken as contracts these trapped or were refused.
  /// </summary>
  [TestCase("/** @param {uint32} x @param {int32} s @returns {uint32} r */ function g(x, s) { return ((x << s) | (x >>> (32 - s))) >>> 0; }", "let a = k + 0xF0000000; for (let i = 0; i < 4; i++) a = g(a + 0x9E3779B9, 7); return a;", 4198646503.0)]
  [TestCase("/** @param {int32} x @returns {int32} r */ function g(x) { return x & 255; }", "return g(k * 1e9) + g(-3.7);", 253.0)]
  [TestCase("/** @param {string} s @returns {string} r */ function g(s) { return s + '!'; }", "return g(undefined).length + g('a' + k).length;", 13.0)]
  [TestCase("/** @param {boolean} b @returns {number} r */ function g(b) { return b ? 1 : 2; }", "return g(k) + g(k === 3) * 10;", 11.0)]
  [TestCase("/** @param {P} p @returns {number} r */ function g(p) { return p.x; }", "return g(new Z(k)) + g(new Z(2));", 5.0)]
  [TestCase("/** @param {P[]} a @returns {number} r */ function g(a) { return a.length; }", "return g([1]) + k;", 4.0)]
  [TestCase("/** @param {Unknown} v @returns {number} r */ function g(v) { return v + 1; }", "return g(k);", 4.0)]
  public void WhatACallPasses_ComesBeforeTheComment(string nested, string body, double node) => AssertOf3(nested, body, node);

  /// <summary>
  /// Equivalence classes of the null a call through a function value passes a function of the file for a stated array (#2396, #4004): the
  /// literal and a variable that may hold it, tested by <c>===</c> and by truth. The parameter kept no null, so the test for it threw.
  /// </summary>
  [TestCase("const g = k % 2 ? counted : tested; return g(null) * 10 + g([new P(k)]);", 3, 71.0)]
  [TestCase("const g = k % 2 ? counted : tested; return g(null) * 10 + g([new P(k)]);", 2, 92.0)]
  [TestCase("const g = k % 2 ? counted : tested; const a = k > 2 ? null : [new P(1)]; return g(a) * 10 + counted(a);", 1, 11.0)]
  [TestCase("const g = k % 2 ? counted : tested; const a = k > 2 ? null : [new P(1)]; return g(a) * 10 + counted(a);", 4, 97.0)]
  public void NullForAStatedArray_ThroughAFunctionValue_IsNull(string body, int k, double node) {
    var result = Import($$"""
      class P { constructor(x) { this.x = x; } }
      /** @param {P[]} a @returns {number} r */
      function counted(a) { return a === null ? 7 : a.length; }
      /** @param {P[]} a @returns {number} r */
      function tested(a) { return a ? a.length + 1 : 9; }
      /** @param {int32} k @returns {number} result */
      export function f(k) { {{body}} }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var module = result.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [k])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [k])), Is.EqualTo(node));
  }

  /// <summary>Error path: a literal of numbers where a function of the file or a method states an array of a class stays refused, by name.</summary>
  [TestCase("/** @param {P[]} a @returns {number} r */ function g(a) { return a.length; }", "g([1])")]
  [TestCase("class Q { /** @param {P[]} a @returns {number} r */ g(a) { return a.length; } }", "new Q().g([1])")]
  public void ALiteralOfNumbers_WhereAFunctionOfTheFileStatesAnArrayOfAClass_IsRefused(string declaration, string call) {
    var result = Import($$"""
      class P { constructor(x) { this.x = x; } }
      {{declaration}}
      /** @param {int32} k @returns {number} result */
      export function f(k) { return {{call}} + k; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("where P is expected"));
  }

  /// <summary>Holds the translation of a function with a nested one to node's value for 3, in the interpreter and in C#.</summary>
  private static void AssertOf3(string nested, string body, double node) {
    var result = Import($$"""
      class P { constructor(x) { this.x = x; } }
      class Z { constructor(x) { this.x = x; } }
      /** @param {P} p @returns {P} doubled */
      function twice(p) { return new P(p.x * 2); }
      /** @param {uint8[]} b @returns {number} total */
      function sum(b) { let s = 0; for (let i = 0; i < b.length; i++) s += b[i]; return s; }
      /** @param {int32} k @returns {number} result */
      export function f(k) {
        {{nested}}
        {{body}}
      }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var module = result.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [3])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [3])), Is.EqualTo(node));
  }
}
