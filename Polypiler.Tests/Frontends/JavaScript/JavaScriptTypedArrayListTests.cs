using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A typed array nothing else holds where a list is expected (#2688): a place that both a list and a typed array of numbers reach is the
/// list of the elements of both, into which the typed array is copied where it enters - a new one, or one a local hands over and uses
/// no more after, but for its length. A store into the list must store what the typed array keeps unchanged, and its length stays fixed. The shape is the
/// Cipher framework's <c>key</c> property, which <c>block/rijndael.js</c> fills with a <c>Uint8Array</c> and every other cipher with an
/// Array. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTypedArrayListTests {

  private const string Field = """
    class Holder {
      constructor() { this._key = null; }
      set key(k) { this._key = k; this.size = k.length; }
      get key() { return this._key ? Array.from(this._key) : null; }
    }
    class Typed extends Holder {
      set key(k) {
        const copy = new Uint8Array(k.length);
        for (let i = 0; i < k.length; i++) copy[i] = k[i] & 0xff;
        const sum = total(copy);
        this._key = copy;
        this.size = copy.length + sum;
      }
      get key() { return this._key ? Array.from(this._key) : null; }
      clear() { if (this._key) clearAll(this._key); }
    }
    function total(a) { let s = 0; for (let i = 0; i < a.length; i++) s += a[i]; return s; }
    function clearAll(a) { for (let i = 0; i < a.length; i++) a[i] = 0; }
    export function run() {
      const h = new Holder();
      h.key = [1, 2, 3];
      const t = new Typed();
      t.key = [300, 2, 3, 4];
      const r = t.key;
      t.clear();
      return h.key.length * 1000 + r[0] * 10 + t.key[0] + t.size;
    }
    """;

  private static string Kind(string made, string converted) => $$"""
    class Holder {
      constructor() { this._key = null; }
      set key(k) { this._key = k; this.size = k.length; }
      get key() { return this._key; }
    }
    class Typed extends Holder {
      set key(k) { const copy = new {{made}}(k.length); for (let i = 0; i < k.length; i++) copy[i] = {{converted}}; this._key = copy; }
      get key() { return this._key; }
    }
    function sum(a) { let s = 0; for (let i = 0; i < a.length; i++) s += a[i]; return s; }
    export function run(typed, plain) { const t = new Typed(); t.key = typed; const h = new Holder(); h.key = plain; return sum(t.key) * 1000 + t.key.length * 100 + sum(h.key) * 10 + h.key.length; }
    export function words() { return run([4294967295, 1], [5]); }
    export function signed() { return run([-1, 2147483648], [7, 8]); }
    export function bytes() { return run([255, 256], [1]); }
    """;

  private static IrModule Imported(string source, params string[] exports) {
    var result = JavaScriptFrontend.Import("typed.mjs", source, exports.Length == 0 ? null : exports);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static string Refused(string source) {
    var result = JavaScriptFrontend.Import("typed.mjs", source);
    Assert.That(result.Module, Is.Null);
    return string.Join("\n", result.Diagnostics);
  }

  private static double Run(IrModule module, string function) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var interpreted = System.Convert.ToDouble(IrInterpreter.Call(module, function, []));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(interpreted));
    return interpreted;
  }

  /// <summary>
  /// Happy path: an accessor over a base-class field a typed array and an Array reach, the typed array's values wrapped as it stores them.
  /// The same file translated by the command gives node's 3497 in Python, Perl and Rust as well.
  /// </summary>
  [Test]
  public void AFieldBothReach_IsTheList() {
    var module = Imported(Field);
    Assert.That(Run(module, "run"), Is.EqualTo(3497.0));
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
  }

  /// <summary>Equivalence classes of the typed arrays: Uint32Array, Int32Array, Uint8Array.</summary>
  [TestCase("Uint32Array", "k[i] >>> 0", "words", 4294967296251.0)]
  [TestCase("Int32Array", "k[i] | 0", "signed", -2147483648648.0)]
  [TestCase("Uint8Array", "k[i] & 0xff", "bytes", 255211.0)]
  public void EveryKind_IsTheListOfItsElements(string made, string converted, string function, double expected)
    => Assert.That(Run(Imported(Kind(made, converted), function), function), Is.EqualTo(expected));

  /// <summary>Boundaries of the length: an empty typed array and one of one element where an Array of two was.</summary>
  [TestCase(0, 20.0)]
  [TestCase(1, 21.0)]
  public void ATypedArrayOfFewElements_IsTheList(int length, double expected)
    => Assert.That(Run(Imported($"class Box {{ constructor() {{ this.held = [1, 2]; }} }}\nexport function run() {{ const b = new Box(); const n = b.held.length; b.held = new Uint8Array({length}); return n * 10 + b.held.length; }}"), "run"), Is.EqualTo(expected));

  /// <summary>Equivalence class of the places: a parameter of a method both reach, kept in a field.</summary>
  [Test]
  public void AParameterBothReach_IsTheList() {
    var module = Imported("""
      class Sink { constructor() { this.values = null; } take(values) { this.values = values; return values.length; } }
      export function run() { const s = new Sink(); const a = s.take([1, 2, 3]); const b = s.take(new Uint8Array(5)); return a * 10 + b + s.values.length * 100; }
      """);
    Assert.That(Run(module, "run"), Is.EqualTo(535.0));
  }

  /// <summary>Equivalence class of the places: a local an Array and a new typed array are assigned to.</summary>
  [Test]
  public void ALocalBothReach_IsTheList() {
    var module = Imported("export function run() { let held = [1, 2, 3]; if (held.length > 2) held = new Uint8Array(2); held[1] = 7; return held.length * 10 + held[1]; }");
    Assert.That(Run(module, "run"), Is.EqualTo(27.0));
  }

  /// <summary>A function of the file both reach gets a copy for each, which keeps the typed array as it is rather than copy it.</summary>
  [Test]
  public void AFunctionOfTheFile_GetsACopyPerKind() {
    var module = Imported("""
      function fill(a) { for (let i = 0; i < a.length; i++) a[i] = 9; return a; }
      export function run() { const t = new Uint8Array(2); fill(t); const l = []; l.push(1); fill(l); return t[0] * 10 + l[0]; }
      """, "run");
    Assert.That(Run(module, "run"), Is.EqualTo(99.0));
    Assert.That(module.Functions.Count(function => function.Name.StartsWith("fill", System.StringComparison.Ordinal)), Is.EqualTo(2));
  }

  /// <summary>
  /// Error paths: the typed array another holder sees - through its buffer, a view of it, or the local writing it, reading it or handing
  /// it on after - stays refused; a read after would not see what the list's holder writes.
  /// </summary>
  [TestCase("const w = new Uint32Array(copy.buffer); w[0] = 1;", "", "copy.buffer")]
  [TestCase("const v = copy.subarray(0, 1);", "v[0] = 5;", "uint8[] another place may hold where a list is expected")]
  [TestCase("", "copy[0] = 5;", "uint8[] another place may hold where a list is expected")]
  [TestCase("", "this.size = copy[0];", "uint8[] another place may hold where a list is expected")]
  [TestCase("", "this.size = total(copy);", "uint8[] another place may hold where a list is expected")]
  [TestCase("keep(copy);", "", "uint8[] another place may hold where a list is expected")]
  public void ATypedArrayAnotherHolds_IsRefused(string before, string after, string refusal) {
    var text = Refused($$"""
      let kept = null;
      function keep(a) { kept = a; }
      function total(a) { let s = 0; for (let i = 0; i < a.length; i++) s += a[i]; return s; }
      class Holder { constructor() { this._key = null; this.size = 0; } set key(k) { this._key = k; this.size = k.length; } get key() { return this._key; } }
      class Typed extends Holder { set key(k) { const copy = new Uint8Array(k.length); {{before}} this._key = copy; {{after}} } get key() { return this._key; } }
      export function run() { const h = new Holder(); h.key = [1]; const t = new Typed(); t.key = [2]; return t.key[0] + h.key[0]; }
      """);
    Assert.That(text, Does.Contain(refusal));
  }

  /// <summary>Error path: a write in a loop around the hand-over runs after it as well.</summary>
  [Test]
  public void AWriteInALoopAroundTheHandOver_IsRefused() {
    var text = Refused("""
      class Box { constructor() { this.held = [0]; } }
      export function run() { const b = new Box(); const copy = new Uint8Array(2); for (let i = 0; i < 2; i++) { copy[i] = i; b.held = copy; } return b.held[1]; }
      """);
    Assert.That(text, Does.Contain("another place may hold where a list is expected"));
  }

  /// <summary>Boundaries of the stores: 255 a Uint8Array keeps, 256 and 300 it wraps, and a step, which may leave the range.</summary>
  [TestCase("b.held[0] = 255;", null)]
  [TestCase("b.held[0] = 256;", "a store of")]
  [TestCase("b.held[0] = 300;", "which would wrap it")]
  [TestCase("b.held[0] += 1;", "which would wrap it")]
  [TestCase("b.held[0]++;", "which would wrap it")]
  [TestCase("b.held.fill(300);", "which would wrap it")]
  public void AStoreIntoTheList_KeepsTheRange(string store, string? refusal) {
    var source = $"class Box {{ constructor() {{ this.held = [1, 2]; }} }}\nexport function run() {{ const b = new Box(); b.held = new Uint8Array(2); {store} return b.held[0]; }}";
    if (refusal is null)
      Assert.That(Run(Imported(source), "run"), Is.EqualTo(255.0));
    else
      Assert.That(Refused(source), Does.Contain(refusal));
  }

  /// <summary>Error paths: a change of the length of a list a typed array may be, which a typed array has fixed.</summary>
  [TestCase("b.held.push(1);")]
  [TestCase("b.held.length = 0;")]
  [TestCase("const h = b.held; h[h.length] = 1;")]
  [TestCase("b.held.push.apply(b.held, [1]);")]
  [TestCase("const n = b.held[0]++;")]
  public void AChangeOfTheLength_IsRefused(string change) {
    var text = Refused($"class Box {{ constructor() {{ this.held = [1, 2]; }} }}\nexport function run() {{ const b = new Box(); b.held = new Uint8Array(2); {change} return b.held[0]; }}");
    Assert.That(text, Does.Contain("typed array"));
  }

  /// <summary>Error path: typed arrays of elements neither of which holds the other's - bytes and signed words - stay a conflict.</summary>
  [Test]
  public void TwoKindsNeitherHolds_AreRefused() {
    var text = Refused("""
      class Box { constructor() { this.held = [1]; } }
      export function run() { const b = new Box(); b.held = new Uint8Array(1); b.held = new Int8Array(1); return b.held[0]; }
      """);
    Assert.That(text, Is.Not.Empty);
  }
}
