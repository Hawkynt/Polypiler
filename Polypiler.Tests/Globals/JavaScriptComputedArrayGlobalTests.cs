using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Globals;

/// <summary>
/// Array variables of the module computed when it loads (#2660), as <c>block/darkcrypt-dfc.js</c> slices its confusion table
/// out of the digits of e: the length is computed from constants and <c>const</c> variables with static values, the global
/// starts as a new array of it, and the module's initializer copies the computed elements into it. What the interpreter
/// computes and what C# compiles and runs; the expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptComputedArrayGlobalTests {

  private const string Tables = """
    /** @type {uint32[]} */
    const E = [10, 11, 12, 13, 14, 15];
    const N = 2;
    /** @type {uint32[]} */
    const RT = E.slice(1, N + 2);
    /** @type {uint32[]} */
    const ALL = [...E];
    /** @type {uint32[]} */
    const PAST = E.slice(3, 99);
    /** @type {uint32[]} */
    const NONE = E.slice(4, 2);
    const V = new Uint8Array([1, 2, 3, 4]);
    const W = V.slice(2);
    /** @param {number} i @returns {number} */
    export function f(i) { RT[0] += 100; return RT.length * 1000 + RT[i] + ALL.length * 10000; }
    /** @returns {number} */
    export function g() { return PAST.length * 100 + PAST[2] + NONE.length * 1000; }
    /** @returns {number} */
    export function h() { W[0] = 9; return W.length * 100 + W[0] * 10 + W[1] + V[2]; }
    """;

  private static double Run(string function, object[] arguments) {
    var imported = JavaScriptFrontend.Import("tables.mjs", Tables, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var interpreted = Convert.ToDouble(IrInterpreter.Call(module, function, arguments));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted));
    return interpreted;
  }

  private static string[] Refusals(string source)
    => JavaScriptFrontend.Import("tables.mjs", source, null).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message).ToArray();

  /// <summary>Happy path and equivalence classes: a slice with bounds from a literal and a const name, and a spread copy, read after a write.</summary>
  [TestCase(0.0, 63111.0)]
  [TestCase(2.0, 63013.0)]
  public void ASliceAndACopyOfATable_AreComputedWhenTheModuleLoads(double i, double node) => Assert.That(Run("f", [i]), Is.EqualTo(node));

  /// <summary>Boundaries: a slice past the end is clamped, an empty one has no element.</summary>
  [Test]
  public void ASlicePastTheEndAndAnEmptyOne_HaveTheirLengths() => Assert.That(Run("g", []), Is.EqualTo(315.0));

  /// <summary>Equivalence class: a slice of a typed array is a copy, which a write does not share with the array sliced.</summary>
  [Test]
  public void ASliceOfATypedArray_IsACopy() => Assert.That(Run("h", []), Is.EqualTo(297.0));

  /// <summary>Equivalence class: a length a call of a function of the file that reads nothing of the module gives folds to its value (#2754).</summary>
  [Test]
  public void ALengthAPureCallGives_Folds() {
    var imported = JavaScriptFrontend.Import("tables.mjs", "const E = [10, 11, 12, 13, 14, 15];\n/** @returns {number} */ function k() { return 2; }\nconst R = E.slice(0, k());\n/** @returns {number} */\nexport function f() { return R.length; }\n", null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [])), Is.EqualTo(2.0));
  }

  /// <summary>Error paths: a length that may depend on what ran before, or that JavaScript throws a RangeError for, stays refused by name.</summary>
  [TestCase("let M = 2;\nconst R = E.slice(0, M);")]
  [TestCase("const A = new Uint8Array(E.slice(1));\nconst R = new Uint8Array(A.length);")]
  [TestCase("const R = new Uint8Array(E.length - 7);")]
  public void AnArrayOfALengthNotKnownInAdvance_StaysRefused(string declarations)
    => Assert.That(Refusals($"const E = [10, 11, 12, 13, 14, 15];\n{declarations}\n/** @returns {{number}} */\nexport function f() {{ return R.length; }}\n"),
      Has.Some.Contains("an array in the variable R of the module that is computed when the module loads"));
}
