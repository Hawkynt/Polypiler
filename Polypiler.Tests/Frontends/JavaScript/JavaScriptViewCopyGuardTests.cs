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
/// A <c>subarray</c> view passed where an array the function only reads is expected (#2675): the <c>Sha2(length, digest.subarray(…))</c>
/// of asymmetric/rainbow.js and the views of faest.js, whose helper is called with whole arrays as well. The view is the array of its
/// elements, copied at the call: the function writes no copy, and nothing it reaches writes the array the view is of. The expected
/// values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptViewCopyGuardTests {

  private const string Digest = """
    /**
     * @param {Uint8Array} data - octets
     * @returns {Uint8Array} sum and length
     */
    function Digest(data) { let s = 0; for (let i = 0; i < data.length; ++i) s = (s + data[i]) & 255; return Uint8Array.from([s, data.length]); }
    """;

  private const string Source = Digest + """
    /**
     * @param {Uint8Array} data - octets
     * @returns {Uint8Array} digest
     */
    function Twice(data) { return Digest(data); }
    /**
     * @param {int32} k - start
     * @returns {int32} result
     */
    export function run(k) {
      const buf = new Uint8Array([1, 2, 3, 4, 5]);
      const whole = Digest(buf);
      const part = Digest(buf.subarray(k));
      const held = buf.subarray(0, k);
      const head = Twice(held);
      const kept = buf.subarray(1, 3);
      const both = Digest(kept);
      return whole[0] * 1000000 + part[0] * 10000 + part[1] * 1000 + head[0] * 10 + head[1] + both[0] * 100000000;
    }
    """;

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("views.mjs", source);

  private static IrModule Imported(string source = Source) {
    var result = Import(source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path and boundaries: a view of all of the array, one from the middle and an empty one at the end, passed directly and through a
  /// <c>const</c>, in the interpreter and in C#.
  /// </summary>
  [TestCase(0, 515155000.0)]
  [TestCase(2, 515123032.0)]
  [TestCase(5, 515000155.0)]
  public void AViewPassedWhereAnArrayIsRead_IsItsElements(int k, double node) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "run", [k])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("run").Invoke(null, [k])), Is.EqualTo(node));
  }

  /// <summary>
  /// Boundary: two views of one array passed to an exported function that only reads both are copied each, as faest.js's
  /// <c>Owf(p, owfKey, 0, owfIn, 0)</c> passes two parts of its key (node gives 13).
  /// </summary>
  [Test]
  public void TwoViewsOfOneArray_ThatTheFunctionOnlyReads_AreCopied() {
    var module = Imported("""
      /** @param {Uint8Array} a @param {Uint8Array} b @returns {number} r */
      export function Both(a, b) { return a[0] * 10 + b[0]; }
      /** @returns {number} r */
      export function f() { const buf = new Uint8Array([1, 2, 3]); const x = buf.subarray(0, 1); const y = buf.subarray(2); return Both(x, y); }
      """);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(13));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(13));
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
  /// Error paths where the function may see the viewed array written while it reads: it writes the parameter, another argument of the
  /// call names the array the view is of - directly, or through a view of it - or the function is one of the caller's own, which
  /// reaches its locals. Called with the whole array as well, the parameter is a view (#2839) and no copy is made; the call is
  /// refused, or gives node's value.
  /// </summary>
  [TestCase("""
    /** @param {Uint8Array} data */
    function Fill(data) { data[0] = 9; return data.length; }
    export function f() { const buf = new Uint8Array([1, 2, 3]); Fill(buf); return Fill(buf.subarray(1)); }
    """, 2.0)]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into */
    function Into(data, into) { into[1] = 7; return data[0]; }
    export function f() { const buf = new Uint8Array([1, 2, 3]); Into(buf, buf); return Into(buf.subarray(1), buf); }
    """, 7.0)]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into */
    function Into(data, into) { into[0] = 7; return data[0]; }
    export function f() { const buf = new Uint8Array([1, 2, 3]); const tail = buf.subarray(1); Into(buf, buf); return Into(buf.subarray(1), tail); }
    """, 7.0)]
  [TestCase(Digest + """
    export function f() {
      const buf = new Uint8Array([1, 2, 3]);
      /** @param {Uint8Array} data */
      function Inner(data) { buf[1] = 7; return Digest(data)[0] + data[0]; }
      Inner(buf);
      return Inner(buf.subarray(1));
    }
    """, 17.0)]
  public void AViewTheFunctionMaySeeWritten_IsNoCopy(string source, double node) {
    var result = Import(source);
    if (result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
      return;

    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(node));
  }

  /// <summary>
  /// Error paths, one per way a function keeps what it is given past the call - a field, its result, a closure, a list of the module:
  /// the caller writes the viewed array after the call and reads it through what was kept, which node sees (9, not the 2 a copy
  /// would hold). The view is no copy there: the call is refused, or the translation gives node's 9.
  /// </summary>
  [TestCase("""
    class Holder { constructor() { /** @type {Uint8Array} */ this.d = new Uint8Array(0); } }
    /** @param {Holder} holder @param {Uint8Array} data */
    function Keep(holder, data) { holder.d = data; return data[0]; }
    export function f() { const buf = new Uint8Array([1, 2, 3]); const h = new Holder(); Keep(h, buf); Keep(h, buf.subarray(1)); buf[1] = 9; return h.d[0]; }
    """)]
  [TestCase("""
    /** @param {Uint8Array} data @returns {Uint8Array} */
    function Pass(data) { return data; }
    export function f() { const buf = new Uint8Array([1, 2, 3]); Pass(buf); const v = Pass(buf.subarray(1)); buf[1] = 9; return v[0]; }
    """)]
  [TestCase("""
    /** @param {Uint8Array} data */
    function Later(data) { return () => data[0]; }
    export function f() { const buf = new Uint8Array([1, 2, 3]); Later(buf); const g = Later(buf.subarray(1)); buf[1] = 9; return g(); }
    """)]
  [TestCase("""
    /** @type {Uint8Array[]} */
    const kept = [];
    /** @param {Uint8Array} data */
    function Push(data) { kept.push(data); return data.length; }
    export function f() { const buf = new Uint8Array([1, 2, 3]); Push(buf); Push(buf.subarray(1)); buf[1] = 9; return kept[1][0]; }
    """)]
  public void AViewTheFunctionKeeps_IsNoCopy(string source) {
    var result = Import(source);
    if (result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
      return;

    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(9));
  }

  /// <summary>
  /// Error paths where the parameter stays the array JSDoc states - the function is exported, so only views reach it here - and the
  /// copy of the view could be told apart: another argument names the viewed array and the function writes it before it reads its
  /// copy (node 7), and a closure the function returns reads the view after the caller writes it (node 9). Main since #2843 gave the
  /// copy's 2 for both, in the interpreter and in C#; before #2843 both were refused. The call is refused, or gives node's value.
  /// </summary>
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {number} r */
    export function Into(data, into) { into[1] = 7; return data[0]; }
    /** @returns {number} r */
    export function f() { const buf = new Uint8Array([1, 2, 3]); return Into(buf.subarray(1), buf); }
    """, 7.0)]
  [TestCase("""
    /** @param {Uint8Array} data @returns {function(): number} r */
    export function Later(data) { return () => data[0]; }
    /** @returns {number} r */
    export function f() { const buf = new Uint8Array([1, 2, 3]); Later(buf); const g = Later(buf.subarray(1)); buf[1] = 9; return g(); }
    """, 9.0)]
  public void AViewPassedToAnExportedFunction_IsNoCopyWhereItCouldBeToldApart(string source, double node) {
    var result = Import(source);
    if (result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
      return;

    var module = result.Module!;
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(node));
  }
}
