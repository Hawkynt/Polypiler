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
}
