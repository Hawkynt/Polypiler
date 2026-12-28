using System;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A field or getter only a class below has, read on an object of the class above that reaches a parameter JSDoc states as the
/// class below (#2824, #2931): node reads it as undefined and throws nothing, so the read tests the object's class and gives undefined
/// where it is not one of the class below; it never traps. The expected values are node's (22).
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedSubclassFieldTests {

  private const string Source = """
    class A { constructor() { this.n = 1; } }
    class B extends A { constructor() { super(); this.m = 7; } get twice() { return this.m * 2; } }
    class C extends B { constructor() { super(); this.m = 9; } }
    /** @param {int32} k @returns {A} */
    function make(k) { if (k > 1) return new C(); if (k > 0) return new B(); return new A(); }
    /** @param {B} b @returns {int32} */
    function seen(b) { return b.m === undefined ? -2 : b.m; }
    /** @param {B} b @returns {string} */
    function plus(b) { return String(b.m + 1); }
    /** @param {B} b @returns {int32} */
    function doubled(b) { return b.twice === undefined ? -2 : b.twice; }
    /** @param {int32} k @returns {int32} */
    export function field(k) { try { return seen(make(k)); } catch (e) { return -1; } }
    /** @param {int32} k @returns {string} */
    export function sum(k) { try { return plus(make(k)); } catch (e) { return "trap"; } }
    /** @param {int32} k @returns {int32} */
    export function getter(k) { try { return doubled(make(k)); } catch (e) { return -1; } }
    /** @param {int32} k @returns {A|null} */
    function maybe(k) { return k > 2 ? null : make(k); }
    /** @param {A|null} a @returns {int32} */
    function seenOrNull(a) { return a.m === undefined ? -2 : a.m; }
    /** @param {A|null} a @returns {int32} */
    function doubledOrNull(a) { return a.twice === undefined ? -2 : a.twice; }
    /** @param {int32} k @returns {int32} */
    export function fieldOrNull(k) { try { return seenOrNull(maybe(k)); } catch (e) { return -1; } }
    /** @param {int32} k @returns {int32} */
    export function getterOrNull(k) { try { return doubledOrNull(maybe(k)); } catch (e) { return -1; } }
    /** @param {int32} k @returns {int32} */
    export function fieldOfUnassigned(k) { try { let a; if (k < 3) a = make(k); return a.m === undefined ? -2 : a.m; } catch (e) { return -1; } }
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

  /// <summary>
  /// Boundary and equivalence classes: the object of the class above, whose field is undefined, and objects of the stated class and
  /// of a class below it, whose field is their own.
  /// </summary>
  [TestCase(0, "-2")]
  [TestCase(1, "7")]
  [TestCase(2, "9")]
  public void AFieldOnlyTheClassBelowHas_ReadsUndefined(int k, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall("field", [k])), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method("field"), new PrototypeCall("field", [k])), Is.EqualTo(expected), "C#");
  }

  /// <summary>Equivalence class: the undefined read used in arithmetic is NaN, as node's undefined + 1 is.</summary>
  [TestCase(0, "NaN")]
  [TestCase(1, "8")]
  [TestCase(2, "10")]
  public void AnUndefinedFieldInArithmetic_IsNaN(int k, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall("sum", [k])), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method("sum"), new PrototypeCall("sum", [k])), Is.EqualTo(expected), "C#");
  }

  /// <summary>Equivalence class: a getter only the class below has reads undefined of an object of the class above, as a field does.</summary>
  [TestCase(0, "-2")]
  [TestCase(1, "14")]
  [TestCase(2, "18")]
  public void AGetterOnlyTheClassBelowHas_ReadsUndefined(int k, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall("getter", [k])), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method("getter"), new PrototypeCall("getter", [k])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Error path: null, or a variable nothing was assigned to, is no object of a class above, and reading a property of it throws
  /// node's TypeError rather than give undefined; the objects beside it read as they do where null cannot reach.
  /// </summary>
  [TestCase("fieldOrNull", 0, "-2")]
  [TestCase("fieldOrNull", 1, "7")]
  [TestCase("fieldOrNull", 2, "9")]
  [TestCase("fieldOrNull", 3, "-1")]
  [TestCase("getterOrNull", 0, "-2")]
  [TestCase("getterOrNull", 1, "14")]
  [TestCase("getterOrNull", 3, "-1")]
  [TestCase("fieldOfUnassigned", 0, "-2")]
  [TestCase("fieldOfUnassigned", 1, "7")]
  [TestCase("fieldOfUnassigned", 3, "-1")]
  public void APropertyOfAnAbsentObject_Throws(string function, int k, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall(function, [k])), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method(function), new PrototypeCall(function, [k])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Boundary: a string field only the class below has, undefined of an object of the class above, and a string that may be null reach
  /// one parameter JSDoc states a string, as in <c>block/cascade.js</c>: the inference ends.
  /// </summary>
  [Test]
  public void AStringParameterNullAndTheUndefinedFieldReach_EndsTheInference() {
    const string source = """
      class A { constructor() { this.n = 1; } }
      class B extends A { constructor() { super(); this.s = "abc"; } }
      /** @param {int32} k @returns {A} */
      function make(k) { if (k > 0) return new B(); return new A(); }
      /** @param {string} s @returns {int32} */
      function given(s) { return s ? 1 : 0; }
      /** @param {int32} k @returns {int32} */
      export function field(k) { return given(make(k).s); }
      /** @param {int32} k @returns {int32} */
      export function text(k) { let t = null; if (k > 0) t = "x"; return given(t); }
      """;
    var import = Task.Run(() => JavaScriptFrontend.Import("m.mjs", source));
    Assert.That(import.Wait(TimeSpan.FromSeconds(30)), Is.True, "the inference does not end");
    Assert.That(import.Result.Module, Is.Not.Null, string.Join("; ", import.Result.Diagnostics));
    Assert.That(IrVerifier.Verify(import.Result.Module!), Is.Empty);
    foreach (var (function, k, expected) in new[] { ("field", 1, "1"), ("text", 0, "0"), ("text", 1, "1") })
      Assert.That(PrototypeFixture.InterpretedOutcome(import.Result.Module!, new PrototypeCall(function, [k])), Is.EqualTo(expected), $"{function}({k})");
  }

  /// <summary>
  /// Equivalence class: of two errors of the file, the name is the native error's own (#3703) and a field only the class below has
  /// reads undefined of an object of the class above, in one body.
  /// </summary>
  [TestCase(0, "Error:undefined:a")]
  [TestCase(1, "Error:9:b")]
  public void AnErrorOfTheClassAbove_HasItsNameAndReadsUndefined(int k, string expected) {
    const string source = """
      class Above extends Error { constructor(m) { super(m); this.code = 7; } }
      class Below extends Above { constructor(m) { super(m); this.extra = 9; } }
      /** @param {int32} k @returns {Above} */
      function make(k) { if (k > 0) return new Below("b"); return new Above("a"); }
      /** @param {int32} k @returns {string} */
      export function told(k) { const e = make(k); return e.name + ":" + e.extra + ":" + e.message; }
      """;
    var import = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(import.Module, Is.Not.Null, string.Join("; ", import.Diagnostics));
    Assert.That(IrVerifier.Verify(import.Module!), Is.Empty);
    Assert.That(PrototypeFixture.InterpretedOutcome(import.Module!, new PrototypeCall("told", [k])), Is.EqualTo(expected), "interpreted");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(import.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(PrototypeFixture.InvokedOutcome(compiled.Method("told"), new PrototypeCall("told", [k])), Is.EqualTo(expected), "C#");
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(Module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(Module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(Module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }
}
