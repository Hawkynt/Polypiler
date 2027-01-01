using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A <c>switch</c> on a number that may be no integer of 32 bits (#2450): it chooses by <c>===</c> (ECMA-262 §14.12.4,
/// CaseClauseIsSelected), so a NaN matches no label and <c>-0</c> the label 0, as serpent.js switches on
/// <c>round % 8</c> of a double. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNumberSwitchTests {

  private const string Source = """
    /** @param {int32} n @returns {number} */
    function pick(n) {
      switch (n) {
        case 0: return 10;
        case 1:
        case 2: return 20;
        case -1: return 30;
        default: return 40;
      }
    }
    export function f(round) { return pick(round % 8); }
    export function g(v) {
      let s = 0;
      switch (v / 2) {
        case 1: s += 1;
        case 2: s += 2; break;
        case 1: s += 100; break;
      }
      return s;
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("switch.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Run(string function, double value) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [value]));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [value])), Is.EqualTo(interpreted));
    return interpreted;
  }

  /// <summary>Happy path, boundaries and equivalence classes: each label, grouped labels, a negative one, the default, a fraction, a NaN and -0.</summary>
  [TestCase(0.0, 10.0)]
  [TestCase(1.0, 20.0)]
  [TestCase(2.0, 20.0)]
  [TestCase(9.0, 20.0)]
  [TestCase(-1.0, 30.0)]
  [TestCase(-8.0, 10.0)]
  [TestCase(0.5, 40.0)]
  [TestCase(double.NaN, 40.0)]
  [TestCase(-0.0, 10.0)]
  public void SwitchOnANumber_ChoosesByStrictEquality(double value, double expected)
    => Assert.That(Run("f", value), Is.EqualTo(expected));

  /// <summary>Equivalence class: a section falls through, and of two equal labels the first wins.</summary>
  [TestCase(2.0, 3.0)]
  [TestCase(4.0, 2.0)]
  [TestCase(3.0, 0.0)]
  public void FallingThroughAndEqualLabels_AsInJavaScript(double value, double expected)
    => Assert.That(Run("g", value), Is.EqualTo(expected));

  /// <summary>Boundary: a label that is no integer is compared as a double (#4129), so only the value 0.5 chooses it.</summary>
  [TestCase(1.0, 1.0)]
  [TestCase(2.0, 2.0)]
  [TestCase(0.0, 2.0)]
  public void LabelOfNoInteger_IsComparedAsADouble(double value, double expected) {
    var module = JavaScriptFrontend.Import("m.mjs", "export function f(v) { switch (v / 2) { case 0.5: return 1; default: return 2; } }").Module!;
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [value])), Is.EqualTo(expected));
  }

}
