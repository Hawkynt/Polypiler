using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Views passed where JSDoc states a typed array (#2839), as <c>asymmetric/faest.js</c> passes <c>sig.subarray(...)</c> to its
/// <c>Uint8Array</c> parameters. A private function's parameter that takes views is a view; a function called from outside keeps
/// the array it states, and the calls that pass a view it writes call a copy for views, whose own calls do the same; a view the
/// function only reads, itself or through a function or a method it hands it to, or inside an array literal, is copied. The
/// expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptViewArgumentTests {

  private const string Source = """
    /** @param {Uint8Array} d @param {int32} k @returns {int32} */
    function bump(d, k) { for (let i = 0; i < d.length; ++i) d[i] = d[i] + k; return d.length; }
    /** @param {int32} k @returns {int32} */
    export function privateWrite(k) {
      const b = new Uint8Array([1, 2, 3, 4]);
      const n = bump(b.subarray(1, 3), k) + bump(b, 1) * 10 + bump(b.subarray(2, 2), 5) * 100;
      return n * 10000 + b[0] * 1000 + b[1] * 100 + b[2] * 10 + b[3];
    }
    /** @param {Uint8Array} buf @param {int32} k @returns {int32} */
    export function pubWrite(buf, k) { buf[0] = k; return buf.length; }
    /** @param {int32} k @returns {int32} */
    export function runPubWrite(k) {
      const b = new Uint8Array([1, 2, 3]);
      const n = pubWrite(b.subarray(1), k) * 10 + pubWrite(b, 7);
      return n * 1000 + b[0] * 100 + b[1] * 10 + b[2];
    }
    /** @param {Uint8Array} a @returns {int32} */
    export function sumAll(a) { let s = 0; for (let i = 0; i < a.length; ++i) s += a[i]; return s; }
    /** @param {int32} k @returns {int32} */
    export function runSum(k) { const b = new Uint8Array([1, 2, 3, k]); return sumAll(b.subarray(1)) * 100 + sumAll(b.subarray(0)) + sumAll(b.subarray(3, 3)) * 7; }
    class Reader {
      /** @param {int32} w */
      constructor(w) { this.w = w; }
      /** @param {Uint8Array} s @param {int32} i @returns {int32} */
      read(s, i) { return s[i] * this.w; }
    }
    /** @param {Uint8Array} s @returns {int32} */
    function first(s) { return s[0]; }
    /** @param {Reader} r @param {Uint8Array} src @returns {int32} */
    export function handed(r, src) { return r.read(src, 1) * 100 + first(src); }
    /** @param {int32} k @returns {int32} */
    export function runHanded(k) { const b = new Uint8Array([4, 5, 6, k]); return handed(new Reader(2), b.subarray(2)); }
    /** @param {Uint8Array[]} parts @returns {int32} */
    function total(parts) {
      let s = 0;
      for (let i = 0; i < parts.length; ++i) { const part = parts[i]; for (let j = 0; j < part.length; ++j) s = s * 10 + part[j]; }
      return s;
    }
    /** @param {int32} k @returns {int32} */
    export function runParts(k) { const b = new Uint8Array([1, 2, k]); return total([b.subarray(1), b]) + total([b.subarray(2)]) * 1000000; }
    /** @param {Uint8Array} sig @param {int32} k @returns {int32} */
    export function inner(sig, k) { sig[sig.length - 1] = k; return sig.length; }
    /** @param {Uint8Array} sig @param {int32} k @returns {int32} */
    export function outer(sig, k) { return inner(sig, k) * 10 + sig[0]; }
    /** @param {int32} k @returns {int32} */
    export function runCascade(k) { const b = new Uint8Array([1, 2, 3]); const n = outer(b.subarray(0, 2), k) * 100 + outer(b, 9); return n * 1000 + b[0] * 100 + b[1] * 10 + b[2]; }
    /** @param {Uint8Array[]} parts @returns {int32} */
    function firsts(parts) { let s = 0; for (let i = 0; i < parts.length; ++i) s = s * 10 + first(parts[i]); return s; }
    /** @param {Uint8Array[]} parts @returns {int32} */
    function both(parts) { return total(parts) * 1000 + firsts(parts); }
    /** @param {int32} k @returns {int32} */
    export function runBoth(k) { const b = new Uint8Array([1, 2, k]); return both([b.subarray(1), b]); }
    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static void AssertResult(string function, int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(Module, function, [argument])), Is.EqualTo(expected), "interpreted");
    Assert.That(Convert.ToDouble(_compiled.Value.Method(function).Invoke(null, [argument])), Is.EqualTo(expected), "C#");
  }

  private static IrFunction[] Named(string name) => [.. Module.Functions.Where(function => function.Name == name || function.OverloadOf == name || IrGenerics.SourceName(function.Name) == name)];

  /// <summary>Happy path and boundaries: a private function writes through a view, an empty one, and the whole array.</summary>
  [TestCase(0, 422345)]
  [TestCase(3, 422675)]
  [TestCase(255, 422235)]
  public void APrivateFunction_WritesThroughTheView(int k, double node) {
    AssertResult("privateWrite", k, node);
    Assert.That(Named("bump").Single().Parameters[0].Type.IsView, Is.True);
  }

  /// <summary>Happy path: a function called from outside keeps its array, and the call that passes a view calls a copy that writes the caller's bytes.</summary>
  [TestCase(0, 23703)]
  [TestCase(3, 23733)]
  [TestCase(255, 26253)]
  public void AFunctionCalledFromOutside_KeepsItsArray_AndACopyTakesTheView(int k, double node) {
    AssertResult("runPubWrite", k, node);
    Assert.That(Named("pubWrite").Select(function => function.Parameters[0].Type.IsView).Order(), Is.EqualTo(new[] { false, true }));
  }

  /// <summary>Equivalence class and boundaries: a view a function only reads is copied, a view of the end, of all of it and of nothing.</summary>
  [TestCase(0, 506)]
  [TestCase(3, 809)]
  [TestCase(255, 26261)]
  public void AViewTheFunctionOnlyReads_IsCopied(int k, double node) {
    AssertResult("runSum", k, node);
    Assert.That(Named("sumAll").Single().Parameters[0].Type.IsView, Is.False);
    Assert.That(Module.Functions.Single(function => function.Name == "runSum").Body.Statements.SelectMany(IrTree.Nodes).OfType<IrIntrinsic>()
      .Count(intrinsic => intrinsic.Op == IrIntrinsicOp.ViewToArray), Is.EqualTo(3));
  }

  /// <summary>Equivalence class: a view handed on to a method no class overrides and to a function, both of which only read it.</summary>
  [TestCase(0, 6)]
  [TestCase(3, 606)]
  [TestCase(255, 51006)]
  public void AViewHandedOnToReaders_IsCopied(int k, double node) {
    AssertResult("runHanded", k, node);
    Assert.That(Named("handed").Single().Parameters[1].Type.IsView, Is.False);
  }

  /// <summary>Equivalence class and boundary: an array literal of views, and one of a single view, for arrays the function only reads.</summary>
  [TestCase(0, 20120)]
  [TestCase(3, 3023123)]
  [TestCase(255, 255275375)]
  public void AnArrayLiteralOfViews_IsCopied(int k, double node) => AssertResult("runParts", k, node);

  /// <summary>
  /// Equivalence class: an array literal of a view and an array of its own handed on whole to a function that only reads the
  /// arrays, and its elements handed to one that only reads them, is copied as well.
  /// </summary>
  [TestCase(0, 20120021)]
  [TestCase(3, 23123021)]
  [TestCase(255, 275375021)]
  public void AnArrayLiteralOfViewsHandedOn_IsCopied(int k, double node) => AssertResult("runBoth", k, node);

  /// <summary>Equivalence class: the copy for views of a function calls the copy for views of the function it calls.</summary>
  [TestCase(0, 2131109)]
  [TestCase(3, 2131139)]
  [TestCase(255, 2133659)]
  public void ACopyForViews_CallsACopyForViews(int k, double node) {
    AssertResult("runCascade", k, node);
    var copy = Named("outer").Single(function => function.Parameters[0].Type.IsView);
    var called = copy.Body.Statements.SelectMany(IrTree.Nodes).OfType<IrCall>().Select(call => call.Function).ToList();
    Assert.That(called.Select(name => Module.Functions.Single(function => function.Name == name).Parameters[0].Type.IsView), Has.Some.True);
  }

  /// <summary>
  /// Error path: a typed array that may be null where a view is expected makes the parameter a view that may be none (#2848),
  /// which traps where it holds none, as node throws a TypeError writing to null; node gives 4 for k of 1.
  /// </summary>
  [Test]
  public void ATypedArrayThatMayBeNull_WhereAViewIsExpected_TrapsWhereNull() {
    var result = JavaScriptFrontend.Import("e.mjs", """
      /** @param {Uint8Array} x @returns {int32} */
      function g(x) { x[0] = 1; return x.length; }
      /** @param {int32} k @returns {int32} */
      export function e(k) { const b = new Uint8Array(3); const m = k > 0 ? new Uint8Array(2) : null; return g(b.subarray(1)) + g(m); }
      """);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Single(function => function.Name == "g").Parameters.Single().Type, Is.EqualTo(IrType.Optional(IrType.Memory(IrType.U8))));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module, "e", [1])), Is.EqualTo(4));
    Assert.That(() => IrInterpreter.Call(result.Module, "e", [0]), Throws.Exception);
  }

  /// <summary>
  /// Error paths: a view in an array literal whose array the function writes, and a view handed to a method a class overrides with
  /// one that writes it, stay the caller's memory, which a stated array cannot be, so they are refused rather than copied.
  /// </summary>
  [TestCase(0)]
  [TestCase(1)]
  public void AViewSomethingMayWrite_IsNotCopied(int which) {
    var result = JavaScriptFrontend.Import("e.mjs", which == 0 ? """
      /** @param {Uint8Array[]} parts @returns {int32} */
      function zap(parts) { const part = parts[0]; part[0] = 9; return parts.length; }
      /** @param {int32} k @returns {int32} */
      export function e(k) { const b = new Uint8Array([1, 2, k]); return zap([b.subarray(1)]) * 10 + b[1]; }
      """ : """
      class A {
        /** @param {Uint8Array} s @returns {int32} */
        read(s) { return s[0]; }
      }
      class B extends A {
        /** @param {Uint8Array} s @returns {int32} */
        read(s) { s[0] = 7; return 0; }
      }
      /** @param {A} r @param {Uint8Array} src @returns {int32} */
      export function handed(r, src) { return r.read(src); }
      /** @param {int32} k @returns {int32} */
      export function e(k) { const b = new Uint8Array([4, 5, k]); return handed(new B(), b.subarray(1)) + handed(new A(), b.subarray(2)) + b[1]; }
      """);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("uint8 view where uint8[] is expected"));
  }

  /// <summary>
  /// Error path: a typed array that may be undefined where a view is expected is refused, as an optional memory holds null alone
  /// (#2848); as a view of no elements the function would take 0 where node takes 7.
  /// </summary>
  [Test]
  public void ATypedArrayThatMayBeUndefined_WhereAViewIsExpected_IsRefused() {
    var result = JavaScriptFrontend.Import("e.mjs", """
      /** @param {Uint8Array} x @returns {int32} */
      function g(x) { if (x === undefined) return 7; x[0] = 1; return x.length; }
      /** @param {int32} k @returns {int32} */
      export function e(k) { const b = new Uint8Array(3); const m = k > 0 ? new Uint8Array(2) : undefined; return g(b.subarray(1)) + g(m); }
      """);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("where a view is expected"));
  }

  private const string ShapesAndViews = """
    /** @param {Uint8Array} out @returns {number} */
    export function mix(out, data) { let t = 0; for (let i = 0; i < data.length; i++) t += data[i]; out[0] = out[0] + 1; return t; }
    /** @param {Uint8Array} out @param {uint8[]} key @returns {number} */
    export function relay(out, key) { return mix(out, key) * 2 + mix(out, [0.5, 1]); }
    /** @param {uint8[]} key @returns {number} */
    export function run(key) {
      const b = new Uint8Array([1, 2, 3]);
      const n = mix(b, [0.25, 1]) + mix(b, key) * 10 + mix(b.subarray(1), [0.5]) * 100 + relay(b.subarray(2), key) * 1000 + relay(b, key) * 10000;
      return n * 1000 + b[0] * 100 + b[1] * 10 + b[2];
    }
    """;

  /// <summary>
  /// Equivalence class: calls of one function called from outside that differ in the shape of one argument (#2849) and in a view passed
  /// for another call copies of both kinds, also from a copy for views, and the function keeps what it states.
  /// </summary>
  [TestCase(new byte[0], 16551785.0)]
  [TestCase(new byte[] { 3, 4 }, 170621785.0)]
  [TestCase(new byte[] { 255 }, 5629101785.0)]
  public void ShapesAndViewsOfOneFunction_EachCallTheirCopy(byte[] key, double node) {
    var result = JavaScriptFrontend.Import("m.mjs", ShapesAndViews);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var mixes = result.Module!.Functions.Where(function => IrGenerics.SourceName(function.Name) == "mix").ToList();
    Assert.That(mixes.Single(function => function.Name == "mix").Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.Array(IrType.U8), IrType.Array(IrType.F64) }));
    Assert.That(mixes.Select(function => (function.Parameters[0].Type.IsView, function.Parameters[1].Type)), Is.SupersetOf(new[] { (false, IrType.Array(IrType.U8)), (true, IrType.Array(IrType.F64)) }));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [key])), Is.EqualTo(node));
  }
}
