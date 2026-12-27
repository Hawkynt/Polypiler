using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Sequences;

/// <summary>
/// <c>slice</c> of a place that holds an Array and a typed array of one array type (#2344): asymmetric/hqc.js and bike.js copy their
/// shared secret, which the setter stores as <c>Array.from</c> of a typed array, out of the getter. Either kind copies into a new one
/// of its kind, so the copy holds both as well. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptMixedSliceTests {

  private const string Source = """
    export class K {
      constructor() { this._s = null; }
      /** @param {uint8[]} b */
      set secret(b) { this._s = b ? Array.from(b) : null; }
      /** @param {number} n */
      fill(n) { const t = new Uint8Array(n); for (let i = 0; i < n; i++) t[i] = i * 7 + 1; this._s = t; }
      get secret() { return this._s ? this._s.slice() : null; }
      /** @returns {number} */
      tail() { const t = this._s.slice(-1); return t.length * 1000 + t[0]; }
      /** @returns {number} */
      mid() { const a = this._s.slice(1, 1); const b = this._s.slice(0); return a.length * 100 + b.length; }
    }
    function sum(a) { let t = 0; for (let i = 0; i < a.length; i++) t = t * 3 + a[i]; return t; }
    export function fromArray() { const k = new K(); k.secret = new Uint8Array([1, 2, 3]); return sum(k.secret) * 10 + k.tail(); }
    export function fromTyped() { const k = new K(); k.fill(4); return sum(k.secret) * 10 + k.tail() + k.mid(); }
    export function none() { const k = new K(); return k.secret === null ? 1 : 0; }
    """;

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("mixed.mjs", source);

  /// <summary>
  /// Happy path, equivalence classes and boundaries: the copy of all of it of the field holding the Array (node gives 1183) and holding the
  /// typed array (2686), with slice(-1), the empty slice(1, 1) and slice(0); the field that is null on the falsy side of ?: (1).
  /// </summary>
  [TestCase("fromArray", 1183.0)]
  [TestCase("fromTyped", 2686.0)]
  [TestCase("none", 1.0)]
  public void SliceOfAJoinedPlace_IsACopyOfIt(string function, double node) {
    var imported = Import(Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(node));
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
  }

  /// <summary>Equivalence class: a parameter the calls pass an Array and a typed array is a joined place too; node gives 2.</summary>
  [Test]
  public void SliceOfAJoinedParameter_IsACopyOfIt() {
    var imported = Import("function g(k) { return k.slice(0).length; } export function f() { return g(Array.from(new Uint8Array([1]))) + g(new Uint8Array(1)); }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [])), Is.EqualTo(2.0));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(2.0));
  }

  /// <summary>
  /// Error paths: map and sort() of the joined place tell an Array from a typed array, and are refused by name - a typed array's map
  /// wraps 300 to 44 where the Array's keeps it, its sort() orders by number where the Array's orders by text.
  /// </summary>
  [TestCase("map((x) => x * 300)", "map of a value that is an Array or a typed array")]
  [TestCase("sort()", "sort() without a comparator, which orders the elements by their text")]
  public void MethodsThatTellThemApart_StayRefused(string call, string refusal) {
    var source = Source.Replace("const t = this._s.slice(-1);", $"const t = this._s.{call};", StringComparison.Ordinal);
    var imported = Import(source);
    Assert.That(imported.Module, Is.Null);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(refusal));
  }

  private static string Changing(string change, string made = "Uint8Array") => $$"""
    class K { constructor() { this._s = null; } }
    export function run() {
      const k = new K(); k._s = new {{made}}([1, 2, 3]); k._s = Array.from(new {{made}}([4, 5, 6]));
      const c = k._s.slice();
      {{change}}
      return c[0] + c.length * 1000;
    }
    """;

  /// <summary>
  /// Error paths and boundaries: a store the typed array wraps - 256 is the first, node keeps 300 as 44 - and a change of the length,
  /// which a typed array has fixed, are refused on the copy as on the place it is a copy of, also through a copy of the copy.
  /// </summary>
  [TestCase("c[0] = 256;", "which would wrap it")]
  [TestCase("c[0] = 300;", "which would wrap it")]
  [TestCase("c[0] = -1;", "which would wrap it")]
  [TestCase("c[0] = 1.5;", "which would wrap it")]
  [TestCase("c[0] += 255;", "which would wrap it")]
  [TestCase("c[0]++;", "which would wrap it")]
  [TestCase("c.fill(300);", "which would wrap it")]
  [TestCase("const first = (a) => { a[0] = 300; }; first(c);", "which would wrap it")]
  [TestCase("const d = c.slice(1); d[0] = 300;", "which would wrap it")]
  [TestCase("c.push(1);", "whose length is fixed")]
  [TestCase("c.length = 1;", "whose length is fixed")]
  [TestCase("c[c.length] = 1;", "whose length is fixed")]
  public void AChangeATypedArrayMakesOtherwise_IsRefusedOfTheCopy(string change, string refusal) {
    var imported = Import(Changing(change));
    Assert.That(imported.Module, Is.Null);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(refusal));
  }

  /// <summary>Equivalence class: a Float32Array rounds a double, and no list keeps both, so the copy both reach is a conflict.</summary>
  [Test]
  public void AStoreAFloat32ArrayRounds_IsRefusedOfTheCopy() {
    var imported = Import(Changing("c[0] = 0.1;", "Float32Array"));
    Assert.That(imported.Module, Is.Null);
  }

  /// <summary>
  /// Boundaries: 0 and 255 are stores both keep, into the copy and not into the place it is a copy of; a Float64Array keeps every number.
  /// </summary>
  [TestCase("c[0] = 0;", "Uint8Array", 3000.0)]
  [TestCase("c[0] = 255;", "Uint8Array", 3255.0)]
  [TestCase("c[0] = 9; c[0] = k._s[0];", "Uint8Array", 3004.0)]
  [TestCase("c.fill(7);", "Uint8Array", 3007.0)]
  [TestCase("c[0] = 0.1;", "Float64Array", 3000.1)]
  public void AStoreBothKeep_IsMadeInTheCopy(string change, string made, double node) {
    var imported = Import(Changing(change, made));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "run", [])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [])), Is.EqualTo(node));
  }

}
