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
/// A stated parameter of an exported function that a call of the file leaves out (#2828), as <c>asymmetric/faest.js</c> calls its
/// exported <c>Prg(key, keyOff, iv, tweak, outLen, lambda, out, outOff)</c> with six arguments. The function keeps the contract
/// JSDoc states; each shape of such a call calls a copy without the parameters it leaves out, an overload named by them, where
/// they are undefined and the tests of them that nothing before could change are decided. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptExportedOmittedArgumentTests {

  private const string Source = """
    /** @param {int32} n @param {Uint8Array} out @param {int32} outOff @returns {Uint8Array} */
    export function fill(n, out, outOff) {
      if (!out) { out = new Uint8Array(n); outOff = 0; }
      for (let i = 0; i < n; ++i) out[outOff + i] = i + 1;
      return out;
    }
    /** @param {int32} n @returns {int32} */
    export function own(n) { const a = fill(n); return a.length * 100 + (n > 0 ? a[n - 1] : 0); }
    /** @param {int32} n @returns {int32} */
    export function into(n) { const b = new Uint8Array(5); fill(n, b, 1); return b[0] * 10000 + b[1] * 1000 + b[2] * 100 + b[3] * 10 + b[4]; }
    /** @param {int32} n @returns {int32} */
    export function offless(n) { const b = new Uint8Array(3); fill(n, b); return b[0] * 100 + b[1] * 10 + b[2]; }
    /** @param {int32} a @param {int32} b @returns {number} */
    export function plus(a, b) { return a + b; }
    /** @param {int32} a @returns {number} */
    export function half(a) { return plus(a); }
    /** @param {int32} a @param {int32} b @returns {int32} */
    function hidden(a, b) { return b === undefined ? -a : a + b; }
    /** @param {int32} a @returns {int32} */
    export function inner(a) { return hidden(a); }
    /** @param {int32} a @param {int32} b @returns {int32} */
    export function kept(a, b) { return a * b; }
    /** @param {int32} a @returns {int32} */
    export function times(a) { return kept(a, 3); }
    /** @param {int32} a @param {int32} b @param {int32} c @returns {int32} */
    export function pick(a, b, c) {
      if (b === undefined && c === undefined && true) return a;
      if (b === undefined || c === undefined) return a + 100;
      return a + b + c;
    }
    /** @param {int32} k @returns {int32} */
    export function runPick(k) { return pick(k) * 10000 + pick(k, 1) * 100 + pick(k, 1, 2); }
    /** @param {int32} a @param {int32} b @returns {int32} */
    export function nulled(a, b) { if (b === null) return -1; return b === undefined ? a : a + b; }
    /** @param {int32} k @returns {int32} */
    export function runNulled(k) { return nulled(k) * 100 + nulled(k, 2); }
    /** @param {int32} n @param {Uint8Array} out @returns {int32} */
    export function late(n, out) { out = n > 0 ? new Uint8Array(n) : out; if (!out) return -1; return out.length; }
    /** @param {int32} k @returns {int32} */
    export function runLate(k) { return late(k); }
    /** @param {int32} n @param {Uint8Array} out @returns {int32} */
    export function chosen(n, out) { let r = 0; if (out) { r = out.length; } else { r = n * 2; } if (out) { r += 1000; } return r; }
    /** @param {int32} k @returns {int32} */
    export function runChosen(k) { return chosen(k); }
    /** @param {int32} n @param {Uint8Array} out @returns {int32} */
    export function looped(n, out) {
      let s = 0;
      for (const x of [1, 2]) s += x;
      const f = () => s + (out ? 1 : 0);
      try { s += 1; } catch (e) { s = 0; }
      if (!out) return f() + n;
      return out.length;
    }
    /** @param {int32} k @returns {int32} */
    export function runLooped(k) { return looped(k); }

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

  /// <summary>Happy path and boundaries: the call leaving out both, so the function makes its own buffer, for no, one and three bytes.</summary>
  [TestCase(0, 0)]
  [TestCase(1, 101)]
  [TestCase(3, 303)]
  public void AnExportedFunctionCalledWithFewerArguments_MakesItsOwnBuffer(int n, double node) => AssertResult("own", n, node);

  /// <summary>Equivalence class: the full call of the same function writes into the caller's buffer at the offset.</summary>
  [TestCase(0, 0)]
  [TestCase(1, 1000)]
  [TestCase(3, 1230)]
  public void TheFullCall_WritesIntoTheCallersBuffer(int n, double node) => AssertResult("into", n, node);

  /// <summary>Boundary: one argument fewer leaves the offset undefined, so every position is NaN and JavaScript stores nothing.</summary>
  [TestCase(0, 0)]
  [TestCase(3, 0)]
  public void OneArgumentFewer_StoresNothing(int n, double node) => AssertResult("offless", n, node);

  /// <summary>Error path: an omitted number the function computes with untested is undefined, and the sum NaN, as in node.</summary>
  [TestCase(0)]
  [TestCase(4)]
  public void AnOmittedNumberReadUntested_GivesNaN(int a) => AssertResult("half", a, double.NaN);

  /// <summary>Equivalence class: a function the file does not export takes the omitted number as before, in itself.</summary>
  [TestCase(2, -2)]
  [TestCase(0, 0)]
  public void AnUnexportedFunction_StillAdmitsTheOmission(int a, double node) {
    AssertResult("inner", a, node);
    Assert.That(Module.Functions.Where(function => function.OverloadOf == "hidden"), Is.Empty);
  }

  /// <summary>Happy path: the exported function keeps the types JSDoc states, and each shape of the calls has its overload.</summary>
  [Test]
  public void AnExportedFunction_KeepsItsContract_AndHasACopyPerShape() {
    var fill = Module.Functions.Single(function => function.Name == "fill");
    Assert.That(fill.Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.I32, IrType.Array(IrType.U8), IrType.I32 }));
    var copies = Module.Functions.Where(function => function.OverloadOf == "fill").Select(function => function.Name).Order(StringComparer.Ordinal);
    Assert.That(copies, Is.EqualTo(new[] { "fill_without_outOff", "fill_without_out_outOff" }));
    var plus = Module.Functions.Single(function => function.Name == "plus");
    Assert.That(plus.Parameters.Select(parameter => parameter.Type.IsOptional), Is.All.False);
  }

  /// <summary>Boundary: the copy that leaves out the buffer decides !out, so it makes its own buffer without a test of it.</summary>
  [Test]
  public void TheCopyWithoutTheBuffer_DecidesItsTest() {
    var copy = Module.Functions.Single(function => function.Name == "fill_without_out_outOff");
    Assert.That(copy.Parameters.Select(parameter => parameter.Name), Is.EqualTo(new[] { "n" }));
    Assert.That(copy.Body.Statements.SelectMany(IrTree.Nodes).OfType<IrIsNull>(), Is.Empty);
  }

  /// <summary>Equivalence classes: tests of && and || of the parameters left out, and a test for null alone of one that is undefined.</summary>
  [TestCase("runPick", 0, 10003)]
  [TestCase("runPick", 3, 40306)]
  [TestCase("runPick", -2, -10199)]
  [TestCase("runNulled", 0, 2)]
  [TestCase("runNulled", 3, 305)]
  [TestCase("runNulled", -2, -200)]
  public void TestsOfTheParametersLeftOut_GiveNodesResults(string function, int k, double node) => AssertResult(function, k, node);

  /// <summary>
  /// Boundaries: an assignment before the test leaves it to run, and a test that takes the else branch keeps it, while one
  /// without an else that is false leaves nothing.
  /// </summary>
  [TestCase("runLate", 0, -1)]
  [TestCase("runLate", 3, 3)]
  [TestCase("runChosen", 0, 0)]
  [TestCase("runChosen", 3, 6)]
  [TestCase("runChosen", -2, -4)]
  public void ACopyDecidesOnlyWhatNothingChanged(string function, int k, double node) {
    AssertResult(function, k, node);
    var late = Module.Functions.Single(candidate => candidate.Name == "late_without_out");
    Assert.That(late.Body.Statements.OfType<IrIf>(), Is.Not.Empty);
    var chosen = Module.Functions.Single(candidate => candidate.Name == "chosen_without_out");
    Assert.That(chosen.Body.Statements.SelectMany(IrTree.Nodes).OfType<IrIsNull>(), Is.Empty);
  }

  /// <summary>Boundary: a lambda that captures the parameter left out may read it later, so the test after it is not decided.</summary>
  [TestCase(0, 4)]
  [TestCase(5, 9)]
  public void ALambdaCapturingTheParameter_LeavesItsTest(int k, double node) {
    AssertResult("runLooped", k, node);
    var looped = Module.Functions.Single(candidate => candidate.Name == "looped_without_out");
    Assert.That(looped.Body.Statements.SelectMany(IrTree.Nodes).OfType<IrIsNull>(), Is.Not.Empty);
  }

  /// <summary>Error paths: the function as a value, a spread argument, and a call leaving out a parameter with a default as well.</summary>
  [TestCase("export function e(n) { const f = plus; return plus(n) + f(n, 1); }", "the function plus as a value, which calls of the file leave arguments out of")]
  [TestCase("export function e(n) { const xs = [1]; return plus(n) + plus(n, ...xs); }", "a spread argument of plus, which calls of the file leave arguments out of")]
  [TestCase("/** @param {int32} a @param {int32} b @param {int32} c @returns {number} */\nexport function d(a, b = 2, c) { return a + b + c; }\nexport function e(n) { return d(n, 1) + d(n); }",
    "a call of d that leaves out b, which it gives a default or no stated type")]
  public void WhatACopyCannotServe_IsRefused(string body, string message) {
    var result = JavaScriptFrontend.Import("e.mjs", "/** @param {int32} a @param {int32} b @returns {number} */\nexport function plus(a, b) { return a + b; }\n" + body);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }
}
