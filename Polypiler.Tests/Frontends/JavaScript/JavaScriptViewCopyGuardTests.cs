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

  /// <summary>
  /// One case per way the viewed array is written while the function reads the parameter (#2675): the call passes the view itself, to a
  /// copy of the function for views, and gives node's value in the interpreter and in C#. Main gave the copy's value for each.
  /// </summary>
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); const other = buf; return g(buf.subarray(1), other); }
    """, 7, TestName = "{m}(the array through a const)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); const other = buf; return g(other.subarray(1), buf); }
    """, 7, TestName = "{m}(a view of the array through a const)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); let v = buf.subarray(0); v = buf.subarray(1); return g(v, buf); }
    """, 7, TestName = "{m}(a view a let holds)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @param {boolean} c @returns {int32} */
    export function h(c) { const buf = new Uint8Array([1, 2, 3, 4]); return g(c ? buf.subarray(1) : buf.subarray(2), buf); }
    /** @returns {int32} */
    export function f() { return h(true); }
    """, 7, TestName = "{m}(a choice of views)")]
  [TestCase("""
    const M = new Uint8Array([1, 2, 3, 4]);
    /** @param {Uint8Array} data @returns {int32} */
    export function g(data) { M[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { return g(M.subarray(1)); }
    """, 7, TestName = "{m}(a variable of the module)")]
  [TestCase("""
    const M = new Uint8Array([1, 2, 3, 4]);
    function w() { M[1] = 7; }
    /** @param {Uint8Array} data @returns {int32} */
    export function g(data) { w(); return data[0]; }
    /** @returns {int32} */
    export function f() { return g(M.subarray(1)); }
    """, 7, TestName = "{m}(a function the callee calls)")]
  [TestCase("""
    export class K { constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); } }
    /** @param {Uint8Array} data @param {K} k @returns {int32} */
    export function g(data, k) { k.b[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const k = new K(); return g(k.b.subarray(1), k); }
    """, 7, TestName = "{m}(a field of an argument)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @param {Uint8Array} b @param {Uint8Array} c @returns {int32} */
    export function h(b, c) { return g(b.subarray(1), c); }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return h(buf, buf); }
    """, 7, TestName = "{m}(one array for two parameters)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into.set(new Uint8Array([7, 7])); return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return g(buf.subarray(1), buf); }
    """, 7, TestName = "{m}(set)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into.fill(7); return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return g(buf.subarray(1), buf); }
    """, 7, TestName = "{m}(fill)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1]++; return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return g(buf.subarray(1), buf); }
    """, 3, TestName = "{m}(an increment)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @param {int32} n @returns {int32} */
    export function g(data, into, n) { if (n > 0) return g(data, into, n - 1); into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return g(buf.subarray(1), buf, 3); }
    """, 7, TestName = "{m}(a call to itself)")]
  [TestCase("""
    const L = [new Uint8Array(4), new Uint8Array(4)];
    /** @returns {Uint8Array} */
    function mk() { return L[0]; }
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const a = mk(), b = mk(); return g(a.subarray(1), b); }
    """, 7, TestName = "{m}(a function that gives a kept array)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {int32} x @returns {int32} */
    export function g(data, x) { return data[0] + x; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return g(buf.subarray(1), buf[1] = 7); }
    """, 14, TestName = "{m}(an argument evaluated later)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {function(): void} act @returns {int32} */
    function g(data, act) { act(); return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); g(buf, () => { buf[0] = 5; }); return g(buf.subarray(1), () => { buf[1] = 7; }); }
    """, 7, TestName = "{m}(a closure of the caller)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const m = new ArrayBuffer(4); const a = new Uint8Array(m); const b = new Uint8Array(m); for (let i = 0; i < 4; ++i) a[i] = i + 1; return g(a.subarray(1), b); }
    """, 7, TestName = "{m}(two typed arrays over one ArrayBuffer)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {int32} x @returns {int32} */
    export function g(data, x) { return data[0] + (x & 0); }
    /** @returns {int32} */
    export function f() { const m = new ArrayBuffer(4); const a = new Uint8Array(m); const w = new Uint32Array(m); for (let i = 0; i < 4; ++i) a[i] = i + 1; return g(a.subarray(1), w[0] = 0x07070707); }
    """, 7, TestName = "{m}(a wider typed array over the ArrayBuffer written by a later argument)")]
  [TestCase("""
    export class K { constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); /** @type {Uint8Array} */ this.c = new Uint8Array([5, 6, 7, 8]); } }
    /** @param {Uint8Array} data @param {K} k @param {string} key @returns {int32} */
    export function g(data, k, key) { k[key][1] = 7; return data[0]; }
    /** @param {string} n @returns {int32} */
    export function h(n) { const k = new K(); return g(k.b.subarray(1), k, n); }
    /** @returns {int32} */
    export function f() { return h("b"); }
    """, 7, TestName = "{m}(a field a key known at run time names)")]
  [TestCase("""
    export class K { constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); /** @type {Uint8Array} */ this.c = new Uint8Array([5, 6, 7, 8]); } }
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @param {K} k @param {string} key @returns {Uint8Array} */
    function at(k, key) { return k[key]; }
    /** @returns {int32} */
    export function f() { const k = new K(); return g(k.b.subarray(1), at(k, "b")); }
    """, 7, TestName = "{m}(a field a function reads by a literal key)")]
  [TestCase("""
    export class K { constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); /** @type {Uint8Array} */ this.c = new Uint8Array([5, 6, 7, 8]); } }
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @param {K} k @param {string} key @returns {Uint8Array} */
    export function at(k, key) { return k[key]; }
    /** @param {string} n @returns {int32} */
    export function h(n) { const k = new K(); return g(k.b.subarray(1), at(k, n)); }
    /** @returns {int32} */
    export function f() { return h("b"); }
    """, 7, TestName = "{m}(a field a function reads by a key known at run time)")]
  [TestCase("""
    export class K { constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); /** @type {Uint8Array} */ this.c = new Uint8Array([5, 6, 7, 8]); } }
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @param {K} k @param {string} key @returns {Uint8Array} */
    function at(k, key) { return k[key]; }
    /** @returns {int32} */
    export function f() { const k = new K(); const a = at(k, "b"); return g(a.subarray(1), k.b); }
    """, 7, TestName = "{m}(a view of a field read by a key)")]
  [TestCase("""
    export class K { constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); /** @type {Uint8Array} */ this.c = new Uint8Array([5, 6, 7, 8]); } }
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @param {K} k @param {string} key @returns {int32} */
    function h(k, key) { return g(k[key].subarray(1), k.b); }
    /** @returns {int32} */
    export function f() { return h(new K(), "b"); }
    """, 7, TestName = "{m}(a view of a field read by a key in the call)")]
  public void AViewWrittenDuringTheCall_IsPassedAsTheView(string source, int node) => AssertGives(source, node);

  /// <summary>Boundary: nothing the call runs writes the viewed array, so the copy is taken and the function stays the one it is.</summary>
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); const o = new Uint8Array(4); return g(buf.subarray(1), o) * 10 + o[1]; }
    """, 27, TestName = "{m}(another array written)")]
  [TestCase("""
    /** @returns {Uint8Array} */
    function mk() { return new Uint8Array(4); }
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const a = mk(), b = mk(); a[1] = 5; return g(a.subarray(1), b) * 10 + b[1]; }
    """, 57, TestName = "{m}(two arrays of one function)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @param {Uint8Array} a @param {Uint8Array} b @returns {int32} */
    export function h(a, b) { return g(a.subarray(1), b); }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); const o = new Uint8Array(4), p = new Uint8Array(4); return h(buf, o) * 10 + h(o, p); }
    """, 27, TestName = "{m}(arrays that change places between calls)")]
  [TestCase("""
    /** @param {Uint8Array} data @returns {int32} */
    export function g(data) { let s = 0; [0, 1].forEach(i => { s += data[i]; }); return s; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return g(buf.subarray(1)); }
    """, 5, TestName = "{m}(a callback that runs within)")]
  [TestCase("""
    /** @param {Uint8Array} data @returns {int32} */
    export function g(data) { const at = (/** @type {int32} */ i) => data[i]; return at(0) + at(1); }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return g(buf.subarray(1)); }
    """, 5, TestName = "{m}(a function inside that is only called)")]
  [TestCase("""
    export class K {
      constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); }
      /** @param {Uint8Array} data @returns {int32} */
      up(data) { this.b[1] = 7; return data[0]; }
      /** @param {Uint8Array} data @returns {int32} */
      two(data) { return this.up(data.subarray(1)); }
    }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return new K().two(buf); }
    """, 2, TestName = "{m}(a method that fills its own buffer)")]
  [TestCase("""
    export class K {
      /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
      g(data, into) { into[1] = 7; return data[0]; }
    }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); const o = new Uint8Array(4); return new K().g(buf.subarray(1), o) * 10 + o[1]; }
    """, 27, TestName = "{m}(a method and another array)")]
  [TestCase("""
    /** @param {Uint8Array} x @returns {Uint8Array} */
    export function id(x) { return x; }
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); let o = new Uint8Array(4); for (let i = 0; i < 2; i++) o = id(o); return g(buf.subarray(1), o) * 10 + o[1]; }
    """, 27, TestName = "{m}(a variable a call of itself gives)")]
  [TestCase("""
    /** @param {Uint8Array} data @returns {int32} */
    export function g(data) { const own = new Uint8Array(data.length); own[0] = 7; return data[0]; }
    /** @param {Uint8Array} x @returns {int32} */
    export function h(x) { const own = new Uint8Array(4); own[1] = 5; return g(own.subarray(1)) * 10 + g(x.subarray(1)); }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return h(buf); }
    """, 52, TestName = "{m}(an array the function makes)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const m = new ArrayBuffer(4); const a = new Uint8Array(m); const n = new ArrayBuffer(4); const b = new Uint8Array(n); for (let i = 0; i < 4; ++i) a[i] = i + 1; return g(a.subarray(1), b) * 10 + b[1]; }
    """, 27, TestName = "{m}(typed arrays over two ArrayBuffers)")]
  [TestCase("""
    /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
    export function g(data, into) { into[1] = 7; return data[0]; }
    /** @returns {int32} */
    export function f() { const m = new ArrayBuffer(4); const a = new Uint8Array(m); const b = new Uint8Array(a); for (let i = 0; i < 4; ++i) a[i] = i + 1; return g(a.subarray(1), b) * 10 + b[1]; }
    """, 27, TestName = "{m}(a typed array made of the elements of another)")]
  public void AViewNothingWrites_IsCopied(string source, int node) {
    var module = AssertGives(source, node);
    Assert.That(module.Functions.Select(function => function.Name), Has.None.Contains("<"));
  }

  /// <summary>Error paths: a member has no copy for views, and a function that keeps the parameter takes none, so a call whose copy
  /// could be told from the view is refused by name (#2675).</summary>
  [TestCase("""
    export class K {
      /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
      g(data, into) { into[1] = 7; return data[0]; }
    }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return new K().g(buf.subarray(1), buf); }
    """, TestName = "{m}(a method)")]
  [TestCase("""
    export class K {
      /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
      static g(data, into) { into[1] = 7; return data[0]; }
    }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return K.g(buf.subarray(1), buf); }
    """, TestName = "{m}(a static method)")]
  [TestCase("""
    export class K {
      /** @param {Uint8Array} data @param {Uint8Array} into */
      constructor(data, into) { into[1] = 7; /** @type {int32} */ this.v = data[0]; }
    }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return new K(buf.subarray(1), buf).v; }
    """, TestName = "{m}(a constructor)")]
  [TestCase("""
    export class A {
      /** @param {Uint8Array} data @param {Uint8Array} into */
      constructor(data, into) { into[1] = 7; /** @type {int32} */ this.v = data[0]; }
    }
    export class K extends A {
      /** @param {Uint8Array} b */
      constructor(b) { super(b.subarray(1), b); }
    }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); return new K(buf).v; }
    """, TestName = "{m}(a constructor of the base)")]
  [TestCase("""
    export class A {
      /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
      g(data, into) { return data[0]; }
    }
    export class K extends A {
      /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
      g(data, into) { into[1] = 7; return data[0]; }
    }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); /** @type {A} */ const k = new K(); return k.g(buf.subarray(1), buf); }
    """, TestName = "{m}(an override)")]
  [TestCase("""
    export class K {
      constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); }
      /** @param {Uint8Array} data @returns {int32} */
      g(data) { this.b[1] = 7; return data[0]; }
      /** @returns {int32} */
      run() { return this.g(this.b.subarray(1)); }
    }
    /** @returns {int32} */
    export function f() { return new K().run(); }
    """, TestName = "{m}(a field)")]
  [TestCase("""
    export class K {
      constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); }
      /** @param {Uint8Array} data @returns {int32} */
      g(data) { this.b[1] = 7; return data[0]; }
      /** @returns {int32} */
      run() { const b = this.b; return this.g(b.subarray(1)); }
    }
    /** @returns {int32} */
    export function f() { return new K().run(); }
    """, TestName = "{m}(a field a local names)")]
  [TestCase("""
    export class K {
      constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); }
      w() { this.b[1] = 7; }
      /** @param {Uint8Array} data @returns {int32} */
      g(data) { this.w(); return data[0]; }
      /** @returns {int32} */
      run() { return this.g(this.b.subarray(1)); }
    }
    /** @returns {int32} */
    export function f() { return new K().run(); }
    """, TestName = "{m}(a field through a method)")]
  [TestCase("""
    export class K {
      constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); }
      /** @param {int32} v */
      set first(v) { this.b[1] = v; }
      /** @param {Uint8Array} data @returns {int32} */
      g(data) { this.first = 7; return data[0]; }
    }
    /** @returns {int32} */
    export function f() { const k = new K(); return k.g(k.b.subarray(1)); }
    """, TestName = "{m}(a field through a setter)")]
  [TestCase("""
    export class K {
      constructor() { /** @type {Uint8Array} */ this.b = new Uint8Array([1, 2, 3, 4]); }
      /** @param {Uint8Array} data @returns {int32} */
      up(data) { this.b[1] = 7; return data[0]; }
      /** @param {Uint8Array} data @returns {int32} */
      two(data) { return this.up(data.subarray(1)); }
      /** @returns {int32} */
      go() { return this.two(this.b); }
    }
    /** @returns {int32} */
    export function f() { return new K().go(); }
    """, TestName = "{m}(a field handed on)")]
  [TestCase("""
    export class K {
      /** @param {Uint8Array} data @returns {function(): number} */
      g(data) { return () => data[0]; }
    }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); const h = new K().g(buf.subarray(1)); buf[1] = 9; return h(); }
    """, TestName = "{m}(a closure a method returns)")]
  [TestCase("""
    /** @param {Uint8Array[]} rows @returns {function(): number} */
    export function g(rows) { const r = rows[0]; return () => r[0]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); const h = g([buf.subarray(1)]); buf[1] = 9; return h(); }
    """, TestName = "{m}(a row a closure keeps)")]
  [TestCase("""
    /** @param {Uint8Array} data */
    export function* g(data) { yield data[0]; yield data[1]; }
    /** @returns {int32} */
    export function f() { const buf = new Uint8Array([1, 2, 3, 4]); let s = 0; for (const x of g(buf.subarray(1))) { s = s * 10 + x; buf[2] = 9; } return s; }
    """, TestName = "{m}(a generator)")]
  [TestCase("""
    export class K {
      /** @param {Uint8Array} data @param {Uint8Array} into @returns {int32} */
      g(data, into) { into[1] = 7; return data[0]; }
    }
    /** @returns {int32} */
    export function f() { const m = new ArrayBuffer(4); const a = new Uint8Array(m); const b = new Uint8Array(m); for (let i = 0; i < 4; ++i) a[i] = i + 1; return new K().g(a.subarray(1), b); }
    """, TestName = "{m}(a method and two typed arrays over one ArrayBuffer)")]
  public void AViewACopyCannotStandFor_IsRefused(string source)
    => Assert.That(Import(source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("uint8 view where uint8[] is expected"));

  private static IrModule AssertGives(string source, int node) {
    var module = Imported(source);
    Assert.That(System.Convert.ToInt32(IrInterpreter.Call(module, "f", [])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToInt32(compiled.Method("f").Invoke(null, [])), Is.EqualTo(node));
    return module;
  }

}
