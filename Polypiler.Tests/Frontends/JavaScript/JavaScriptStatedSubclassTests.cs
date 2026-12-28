using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// An object of a class where JSDoc states a class below it (#2824), as <c>crypto/rfc3211wrap.js</c> hands the
/// <c>IAlgorithmInstance</c> that <c>CreateInstance</c> returns to a parameter stating <c>IBlockCipherInstance</c>: JavaScript
/// uses it as it is, so the parameter holds the class above, and a member only the class below has is read through a checked
/// cast at that member: it traps where node throws its TypeError, which a catch catches, and nowhere earlier. The expected values
/// are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedSubclassTests {

  private const string Source = """
    class A {
      constructor() { this.n = 1; }
      /** @returns {int32} */
      Base() { return this.n; }
    }
    class B extends A {
      constructor() { super(); this.m = 7; }
      /** @returns {int32} */
      Own() { return this.m + this.n; }
    }
    class C extends B {
      constructor() { super(); this.m = 9; }
    }
    class Engine {
      /** @param {B} b */
      constructor(b) { this.b = b; }
      /** @returns {int32} */
      Run() { return this.b.Own() * 10 + this.b.Base(); }
    }
    /** @param {int32} k @returns {A} */
    function make(k) { if (k > 1) return new C(); if (k > 0) return new B(); return new A(); }
    /** @param {B} b @returns {int32} */
    function twice(b) { return b.Own() * 2; }
    /** @param {int32} k @returns {int32} */
    export function g(k) {
      try {
        /** @type {B} */
        const b = make(k);
        return twice(b);
      } catch (e) {
        return -1;
      }
    }
    /** @param {B} b @param {boolean} deep @returns {int32} */
    function use(b, deep) { let r = b.Base(); if (deep) r += b.Own(); return r; }
    /** @param {int32} k @returns {int32} */
    export function late(k) {
      try {
        return use(make(0), k > 0);
      } catch (e) {
        return -1;
      }
    }
    /** @param {int32} k @returns {int32} */
    export function f(k) {
      try {
        /** @type {B} */
        const b = make(k);
        return new Engine(b).Run();
      } catch (e) {
        return -1;
      }
    }
    class Tool {
      /** @param {B} b @returns {int32} */
      Twice(b) { return b.Own() * 2; }
      /** @param {B} b @returns {int32} */
      Plain(b) { return b.Base(); }
      /** @param {int32} k @returns {B} */
      Make(k) { return make(k); }
    }
    /** @param {int32} k @returns {int32} */
    export function method(k) {
      try {
        return new Tool().Twice(make(k));
      } catch (e) {
        return -1;
      }
    }
    /** @param {int32} k @returns {int32} */
    export function untouched(k) {
      try {
        return new Tool().Plain(make(k));
      } catch (e) {
        return -1;
      }
    }
    /** @param {int32} k @returns {int32} */
    export function returned(k) {
      try {
        const tool = new Tool();
        return tool.Twice(tool.Make(k));
      } catch (e) {
        return -1;
      }
    }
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

  private static void AssertOutcome(string function, int argument, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall(function, [argument])), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method(function), new PrototypeCall(function, [argument])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Happy path, boundary and error path: an object of the stated class, of a class two levels below the one returned, and of
  /// the class returned itself, whose cast traps into the catch, passed to a constructor that keeps it in a field.
  /// </summary>
  [TestCase(1, "81")]
  [TestCase(2, "101")]
  [TestCase(0, "-1")]
  public void AnObjectKeptInAField_IsCast(int k, string expected) => AssertOutcome("f", k, expected);

  /// <summary>Equivalence class: the object passed to a module function that states the class below.</summary>
  [TestCase(1, "16")]
  [TestCase(2, "20")]
  [TestCase(0, "-1")]
  public void AnObjectPassedToAFunction_IsCast(int k, string expected) => AssertOutcome("g", k, expected);

  /// <summary>Boundary: an object of the class above that never meets a member only the class below has works, as in node; the trap comes at that member.</summary>
  [TestCase(0, "1")]
  [TestCase(1, "-1")]
  public void TheCast_TrapsAtTheMemberOnly(int k, string expected) => AssertOutcome("late", k, expected);

  /// <summary>
  /// Equivalence class (#2753): the object passed to a method that states the class below, as <c>block/cascade.js</c> hands
  /// <c>AlgorithmFramework.Find</c>'s <c>Algorithm</c> to <c>_maxKeyLength</c>, which states <c>BlockCipherAlgorithm</c>.
  /// </summary>
  [TestCase(1, "16")]
  [TestCase(2, "20")]
  [TestCase(0, "-1")]
  public void AnObjectPassedToAMethod_IsCast(int k, string expected) => AssertOutcome("method", k, expected);

  /// <summary>Boundary: a method that reads only what the class above has works for every object, as in node.</summary>
  [TestCase(0, "1")]
  [TestCase(1, "1")]
  [TestCase(2, "1")]
  public void AMethodThatReadsTheClassAbove_NeverTraps(int k, string expected) => AssertOutcome("untouched", k, expected);

  /// <summary>
  /// Equivalence class (#2753): a method whose result JSDoc states as the class below and that returns an object of the class above,
  /// as <c>mac/dmac.js</c>'s <c>_newDESInstance</c> returns <c>CreateInstance</c>'s <c>IAlgorithmInstance</c>, passed on to a method.
  /// </summary>
  [TestCase(1, "16")]
  [TestCase(2, "20")]
  [TestCase(0, "-1")]
  public void AResultStatedAsTheClassBelow_IsCastWhereItIsUsed(int k, string expected) => AssertOutcome("returned", k, expected);

  private const string Hierarchy = """
    class A {
      constructor() { this.n = 1; }
      /** @returns {int32} */
      Base() { return this.n; }
    }
    class B extends A {
      constructor() { super(); this.m = 7; }
      /** @returns {int32} */
      Own() { return this.m + this.n; }
    }
    class C extends B {
      constructor() { super(); this.m = 9; }
    }
    class Reader {
      /** @param {B} b @returns {int32} */
      Read(b) { return b.Base(); }
    }
    class OwnReader extends Reader {
      /** @param {B} b @returns {int32} */
      Read(b) { return b.Own(); }
    }
    class WideReader {
      /** @param {A} a @returns {int32} */
      Read(a) { return a.Base(); }
    }
    class NarrowReader extends WideReader {
      /** @param {B} b @returns {int32} */
      Read(b) { return b.Own(); }
    }
    /** @param {boolean} own @returns {Reader} */
    function reader(own) { if (own) return new OwnReader(); return new Reader(); }
    /** @param {int32} k @returns {A} */
    function make(k) { if (k > 1) return new C(); if (k > 0) return new B(); return new A(); }

    """;

  /// <summary>
  /// Equivalence class (#2753): a method and its override keep one parameter where a call passes either an object of the class
  /// above: through the class the methods share, to the override alone, to the overridden method alone, and to an override that
  /// states the class below where the method it overrides states the class above. Each call is a module of its own, since a second
  /// call would widen the other method.
  /// </summary>
  [TestCase("reader(k !== 1).Read(make(k))", "-1", "1", "10")]
  [TestCase("new OwnReader().Read(make(k)) + new Reader().Read(new B())", "-1", "9", "11")]
  [TestCase("new Reader().Read(make(k)) + new OwnReader().Read(new B())", "9", "9", "9")]
  [TestCase("new NarrowReader().Read(make(k)) + new WideReader().Read(make(k))", "-1", "9", "11")]
  public void AnObjectPassedToAnOverriddenMethod_WidensEveryOverride(string call, params string[] expected) {
    var source = $"{Hierarchy}/** @param {{int32}} k @returns {{int32}} */\nexport function f(k) {{ try {{ return {call}; }} catch (e) {{ return -1; }} }}\n";
    var imported = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.Multiple(() => {
      for (var k = 0; k < expected.Length; ++k) {
        Assert.That(PrototypeFixture.InterpretedOutcome(imported.Module!, new PrototypeCall("f", [k])), Is.EqualTo(expected[k]), $"interpreted, k = {k}");
        Assert.That(PrototypeFixture.InvokedOutcome(compiled.Method("f"), new PrototypeCall("f", [k])), Is.EqualTo(expected[k]), $"C#, k = {k}");
      }
    });
  }

  /// <summary>
  /// Equivalence class (#2753 with #2936): an optional parameter of a method and of its override, which one call passes null for and
  /// another an object of the class above, is null in both and holds the class above in both.
  /// </summary>
  [Test]
  public void ANullAndAnObjectOfTheClassAbove_ReachAnOptionalParameterOfEveryOverride() {
    const string source = Hierarchy + """
      class Taker {
        /** @param {B} [b] @returns {int32} */
        Take(b) { return b === null ? 5 : b.Base(); }
      }
      class OwnTaker extends Taker {
        /** @param {B} [b] @returns {int32} */
        Take(b) { return b === null ? 15 : b.Own(); }
      }
      /** @param {int32} k @returns {int32} */
      export function f(k) { try { return new Taker().Take(null) * 100 + new OwnTaker().Take(make(k)); } catch (e) { return -1; } }
      /** @param {int32} k @returns {int32} */
      export function g(k) { try { return new OwnTaker().Take(null) * 100 + new Taker().Take(make(k)); } catch (e) { return -1; } }
      """;
    var imported = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.Multiple(() => {
      foreach (var (function, k, expected) in new[] { ("f", 0, "-1"), ("f", 1, "508"), ("f", 2, "510"), ("g", 0, "1501"), ("g", 1, "1501"), ("g", 2, "1501") }) {
        Assert.That(PrototypeFixture.InterpretedOutcome(imported.Module!, new PrototypeCall(function, [k])), Is.EqualTo(expected), $"interpreted, {function}({k})");
        Assert.That(PrototypeFixture.InvokedOutcome(compiled.Method(function), new PrototypeCall(function, [k])), Is.EqualTo(expected), $"C#, {function}({k})");
      }
    });
  }
}
