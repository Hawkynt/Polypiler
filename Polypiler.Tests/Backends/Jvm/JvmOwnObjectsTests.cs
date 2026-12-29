using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Optimize;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The numbers in the objects a module makes for itself (#4244). The oracles are the interpreter on the module before the
/// pass, and java; the values java gives for fractions are those of the arithmetic written beside them.
/// </summary>
[TestFixture]
public sealed class JvmOwnObjectsTests {

  private const string Table = "const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6, 5]); ";

  private const string Match = "class Match { /** @param {number} distance @param {number} length */ constructor(distance, length) { this.distance = distance; this.length = length; } } ";

  /// <summary>Counts through the table in steps an object gives.</summary>
  private const string Walk = "let t = 0; for (let p = 0; p < T.length;) { const m = find(p); t = (t * 31 + T[p] + (m.length | 0)) | 0; p += m.length; } return (t + n) | 0;";

  private static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("Owned.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Owned" };
  }

  private static IrModule Same(IrModule module) {
    var legalized = JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    foreach (var n in new[] { 0, 1, 2, 5, 8 })
      Assert.That(FloatCountersTests.Called(legalized, "f", n), Is.EqualTo(FloatCountersTests.Called(module, "f", n)), $"n = {n}");
    return legalized;
  }

  /// <summary>Whether <c>f</c> reads the lengths of its objects as integers: its position is one then.</summary>
  private static bool IsWhole(string source) {
    var f = Same(Script(source)).Functions.Single(function => function.Name == "f");
    return f.Locals.All(local => local.Type != IrType.F64);
  }

  private static string F(string body, string more = "") => $"{Table}{Match}{more} export function f(n) {{ n = n | 0; {body} }}";

  private const string Find = "function find(p) { return new Match(p, p > 3 ? 2 : 1); }";

  /// <summary>Test design 1: objects that are made, chosen, compared, handed on and returned, as long as the module keeps none.</summary>
  [TestCase(Find, Walk, TestName = "AFunctionReturnsIt")]
  [TestCase("function find(p) { if (p > 3) return new Match(0, 2); const m = new Match(p, 1); m.length = 6 / 3; return m; }", Walk, TestName = "AVariableHoldsItAndAStoreFollows")]
  [TestCase("function find(p) { const a = new Match(p, 1), b = new Match(p, 2); return p > 3 ? a : b; }", Walk, TestName = "AConditionalChoosesIt")]
  [TestCase("/** @param {Match} m */ function size(m) { return m.length; } function find(p) { const m = new Match(0, p > 3 ? 2 : 1); return new Match(size(m), 2); }", Walk, TestName = "APrivateFunctionTakesIt")]
  [TestCase("class Finder { constructor(k) { this.k = k | 0; } /** @param {number} p @param {number} most */ find(p, most) { let length = 1; while (length < most && T[p + length] === T[p]) ++length; return new Match(p - this.k, length); } }",
    "const finder = new Finder(n); let t = 0; for (let p = 0; p < T.length;) { const m = finder.find(p, 3); t = (t * 31 + T[p]) | 0; p += m.length; } return t;", TestName = "AMethodReturnsIt")]
  [TestCase("class Maker { static of(p) { return new Match(p, p > 3 ? 2 : 1); } } function find(p) { return Maker.of(p); }", Walk, TestName = "AStaticMethodReturnsIt")]
  public void AnObjectOfTheModule_HoldsWholeNumbers(string more, string body) => Assert.That(IsWhole(F(body, more)), Is.True);

  /// <summary>Test design 2: an object others can hold while the module still reads it, or that they give it.</summary>
  [TestCase("class Holder { constructor() { this.last = new Match(0, 1); } } const H = new Holder(); " + Find, Walk, TestName = "AFieldKeepsIt")]
  [TestCase("let last = new Match(0, 1); function find(p) { last = new Match(p, p > 3 ? 2 : 1); return last; }", Walk, TestName = "AGlobalKeepsIt")]
  [TestCase("function find(p) { const all = [new Match(p, 1), new Match(p, 2)]; return all[p > 3 ? 1 : 0]; }", Walk, TestName = "AnArrayKeepsIt")]
  [TestCase(Find + " /** @param {Match} m */ export function size(m) { return m.length; }", Walk, TestName = "APublicFunctionTakesIt")]
  [TestCase(Find, "let s = 0; const one = new Match(0, 1); [1, 2].forEach(x => { s = (s + one.length + x) | 0; }); " + Walk, TestName = "ALambdaCapturesIt")]
  [TestCase("function* all(p) { const m = new Match(p, 1); yield 1; yield m.length; } " + Find, "for (const x of all(n)) n = (n + x) | 0; " + Walk, TestName = "AGeneratorHoldsIt")]
  [TestCase("class Far extends Match { constructor(p) { super(p, 1); } } export function far(p) { return new Far(p).distance; } " + Find, Walk, TestName = "AClassExtendsIt")]
  [TestCase("class Other { constructor(k) { this.length = k / 2; } } export function other(k) { return new Other(k).length; } /** @param {Other} o */ export function sized(o) { return o.length; } " + Find, Walk, TestName = "AnotherClassHasAFieldOfTheName")]
  public void AnObjectOthersHold_HoldsAnything(string more, string body) => Assert.That(IsWhole(F(body, more)), Is.False);

  /// <summary>Test design 2: Java code may call a method of an object it got, with what it has written there.</summary>
  [Test]
  public void AMethodOfTheObject_ReadsAnything()
    => Assert.That(IsWhole(F(Walk, Find).Replace("this.length = length; }", "this.length = length; } size() { return this.length; }", StringComparison.Ordinal)), Is.False);

  /// <summary>Test design 3: each number the module stores counts, from whatever constructor, and one that is computed there is what others make of it.</summary>
  [TestCase("this.length = length;", "new Match(p, p > 3 ? 1.5 : 1)", false)]
  [TestCase("this.length = length;", "new Match(1.5, 1)", true)]
  [TestCase("this.length = length;", "p > 3 ? new Match(0, 1.5) : new Match(0, 1)", false)]
  [TestCase("this.length = length + 1;", "new Match(p, 1)", false)]
  [TestCase("length = length + 1; this.length = length;", "new Match(p, 1)", false)]
  [TestCase("this.length = length; if (this.length > 1) this.length = 1;", "new Match(p, 2)", false)]
  [TestCase("this.length = length; if (length > 1) this.length = 6 / 3;", "new Match(p, 2)", true)]
  [TestCase("this.length = distance;", "new Match(p > 3 ? 2 : 1, 0.5)", true)]
  public void WhatTheConstructorStores_IsWhatItIsGiven(string stores, string made, bool isWhole)
    => Assert.That(IsWhole(F(Walk, $"function find(p) {{ return {made}; }}").Replace("this.length = length;", stores, StringComparison.Ordinal)), Is.EqualTo(isWhole));

  private const string Sharp = "public sealed class Match { public double length; public Match(double length) { this.length = length; } } "
    + "public static class Owned { static readonly int[] T = { 3, 1, 4, 1, 5, 9, 2, 6, 5 }; static Match Find(int p) { return new Match(p > 3 ? 2 : 1); } "
    + "public static int f(int n) { int t = n; for (double p = 0; p < T.Length;) { Match m = Find((int)p); t = unchecked(t * 31 + T[(int)p]); p += m.length; } return t; } ";

  /// <summary>Test design 1 and 2: what C# can declare besides: an interface that names the class, a function value that gives an object, a reference to an argument.</summary>
  [TestCase("}", true)]
  [TestCase("} public interface IFound { Match Best { get; } }", false)]
  [TestCase("static readonly double One = new Match(1).length; public static double First() { return One; } }", true)]
  [TestCase("public static double Any(int n) { System.Func<int, Match> find = Find; return find(n).length; } }", false)]
  [TestCase("public static void Half(ref double x) { x = x / 2; } }", true)]
  public void WhatCSharpDeclares_CountsToo(string rest, bool isWhole) {
    var imported = CSharpFrontend.Import("Owned.cs", Sharp + rest);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    Assert.That(Same(imported.Module!).Functions.Single(function => function.Name == "f").Locals.All(local => local.Type != IrType.F64), Is.EqualTo(isWhole));
  }

  /// <summary>Test design 3: a constructor that gives its argument to a reference stores what comes back.</summary>
  [Test]
  public void AnArgumentAReferenceChanges_IsNotHandedOn() {
    var imported = CSharpFrontend.Import("Owned.cs", (Sharp + "public static void Half(ref double x) { x = x / 2; } }").Replace("{ this.length = length; }", "{ Owned.Half(ref length); this.length = length + 1; if (length > 5) this.length = length; }", StringComparison.Ordinal));
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    Assert.That(Same(imported.Module!).Functions.Single(function => function.Name == "f").Locals.Any(local => local.Type == IrType.F64), Is.True);
  }

  private const string Fractions = "/** @param {number} p @param {number} by */ export function step(p, by) { return new Match(p, by); } ";

  /// <summary>Test design 3: a function only others call gives its numbers to them; one the module calls too, or that looks at the object itself, does not.</summary>
  [TestCase(Fractions, "", true)]
  [TestCase("/** @param {number} p @param {number} by */ export function step(p, by) { return p > 3 ? new Match(p, by) : p > 2 ? new Match(by, 1) : new Match(1, by); } ", "", true)]
  [TestCase("/** @param {number} p @param {number} by */ export function step(p, by) { return new Match(p, by).length > 1 ? new Match(p, by) : new Match(1, by); } ", "", false)]
  [TestCase(Fractions, "const h = step(0, n / 2); if (h.distance > 0) return 1; ", false)]
  [TestCase("/** @param {number} p @param {number} by */ export function step(p, by) { const m = new Match(p, by); return m.length; } ", "", false)]
  public void AFunctionOnlyOthersCall_KeepsItsNumbers(string step, string call, bool isWhole)
    => Assert.That(IsWhole(F(call + Walk, step + Find)), Is.EqualTo(isWhole));

  /// <summary>Test design 4: Java code gets the fractions it passes, and the calls of the module stay as they are.</summary>
  [Test]
  public void JavaCode_MayPassFractions() {
    var module = Script(F("const finder = new Finder(n); let t = 0; for (let p = 0; p < T.length;) { const m = finder.find(p, 3); t = (t * 31 + T[p]) | 0; p += m.length; } return t;",
      "export class Finder { constructor(k) { this.k = k | 0; } /** @param {number} p @param {number} most */ find(p, most) { if (p > 100) return new Match(p - this.k, most); return new Match(p, T[p | 0] > 3 ? 2 : 1); } }"));
    var legalized = Same(module);
    Assert.That(legalized.Functions.Any(function => function.Name == "find$whole"), Is.True);
    var printed = RunHarness(JvmEmitter.Emit(legalized, JvmProfile.Default), """
      public class Harness {
        public static void main(String[] args) {
          Finder finder = new Finder(1);
          Match far = finder.find(101.5, 2.25), near = finder.find(1.5, 3);
          far.length += 0.5;
          System.out.println(far.distance + " " + far.length + " " + near.distance + " " + near.length + " " + new Match(0.5, 0.25).length + " " + Owned.f(1));
        }
      }
      """);
    Assert.That(printed, Is.EqualTo($"100.5 2.75 1.5 1.0 0.25 {FloatCountersTests.Called(module, "f", 1).Split(' ').Last()}"));
  }

}
