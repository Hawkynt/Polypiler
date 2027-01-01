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
/// A view where a typed array is expected (#2757): a place both a typed array and a <c>subarray</c> of one reach is a view, the
/// whole array a view of all of it, so that a write through the view is seen by the array as in node. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptViewMeetingTests {

  private const string Source = """
    function s(a) { let t = 0; for (const x of a) t += x; return t; }
    function bump(a) { for (let i = 0; i < a.length; i++) a[i] = a[i] + 1; return a.length; }
    /** @param {number} k */
    export function sums(k) { const u = new Uint8Array([1, 2, 3, 4]); return s(u) * 100 + s(u.subarray(k)); }
    function show(t) { let s = ""; for (let i = 0; i < t.length; i++) s += (i > 0 ? "," : "") + t[i]; return s; }
    export function written() { const u = new Uint8Array([1, 2, 3, 4]); const n = bump(u.subarray(2)) + bump(u); return show(u) + ":" + n; }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("views.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path and boundaries: a function given an array and a view of it, the view from 1, of all of it, empty at the end, and of the
  /// last element, in the interpreter and in C#.
  /// </summary>
  [TestCase(1.0, 1009.0)]
  [TestCase(0.0, 1010.0)]
  [TestCase(4.0, 1000.0)]
  [TestCase(3.0, 1004.0)]
  public void AnArrayAndAViewOfIt_AreSummedAlike(double k, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "sums", [k])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method("sums").Invoke(null, [k])), Is.EqualTo(expected));
  }

  /// <summary>A write through the view and through the whole array, both seen by the array.</summary>
  [Test]
  public void AWriteThroughTheView_IsSeenByTheArray() {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(IrInterpreter.Call(module, "written", []), Is.EqualTo("2,3,5,6:6"));
    Assert.That(compiled.Method("written").Invoke(null, []), Is.EqualTo("2,3,5,6:6"));
  }

  /// <summary>
  /// Equivalence class: views of two kinds reach a parameter JSDoc states as <c>uint8[]</c>, one of a stated array and one of the
  /// array itself; the inference ends, as it did not while the join of two views kept the second one. Boundaries: empty first, all first.
  /// </summary>
  [TestCase(2.0, 170.0)]
  [TestCase(0.0, 200.0)]
  [TestCase(4.0, 100.0)]
  public void ViewsOfTwoKinds_ReachOneStatedParameter(double k, double expected) {
    var module = Imported("""
      /**
       * @param {uint8[]} v
       * @returns {number}
       */
      function sum(v) { let s = 0; for (let i = 0; i < v.length; ++i) s += v[i]; return s; }
      /**
       * @param {uint8[]} src
       * @param {number} k
       * @returns {number}
       */
      function head(src, k) { return sum(src.subarray(0, k)); }
      /** @param {number} k */
      export function f(k) {
        const own = new Uint8Array(4);
        for (let i = 0; i < 4; ++i) own[i] = 10 * (i + 1);
        return head(own, k) + 2 * sum(own.subarray(k));
      }
      """);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [k])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence class: a view or the whole typed array kept in a field is a memory over the array, through which a write is seen by
  /// the array. Both arms: the whole array, and a view of it from 1.
  /// </summary>
  [TestCase(true, 392.0)]
  [TestCase(false, 219.0)]
  public void AViewOrItsArrayKeptInAField_IsAMemoryOverTheArray(bool whole, double expected) {
    var module = Imported("""
      class H {
        /**
         * @param {uint8[]} d
         * @param {bool} k
         */
        constructor(d, k) { let v = d.subarray(1); if (k) v = d; this.v = v; }
      }
      /** @param {bool} k */
      export function f(k) { const d = new Uint8Array([1, 2, 3]); const h = new H(d, k); h.v[0] = 9; return h.v.length * 100 + d[0] * 10 + d[1]; }
      """);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [whole])), Is.EqualTo(expected));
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
  /// Error path: an array that may be null where a view is expected makes a view that may be none (#2848); the view of null traps
  /// where node throws a TypeError, 'a is not iterable'.
  /// </summary>
  [Test]
  public void AnArrayThatMayBeNull_WhereAViewIsExpected_TrapsOnNull() {
    var result = JavaScriptFrontend.Import("views.mjs", """
      function s(a) { let t = 0; for (const x of a) t += x; return t; }
      /** @param {number} k */
      export function f(k) { const u = new Uint8Array([1, 2]); const w = k > 0 ? u : null; return s(u.subarray(1)) + s(w); }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [1.0])), Is.EqualTo(5.0), "interpreter");
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [1.0])), Is.EqualTo(5.0), "C#");
    Assert.That(() => IrInterpreter.Call(result.Module!, "f", [0.0]), Throws.Exception, "interpreter");
    Assert.That(() => compiled.Method("f").Invoke(null, [0.0]), Throws.Exception, "C#");
  }
}
