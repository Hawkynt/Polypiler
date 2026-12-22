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
/// <c>++</c> and <c>--</c> of a local JSDoc states an integer keep its type (#2394): the step is the exact
/// integer one past the value, checked into the local as <c>x += 1</c> is (#1416), so that a counter pushed
/// into a byte list, as <c>rle.js</c> pushes its run length, leaves the list one of bytes. The expected values
/// are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedStepTests {

  private const string Source = """
    /** @param {int32} n @returns {uint8[]} */
    function runs(n) { /** @type {uint8[]} */ const r = []; /** @type {int32} */ let k = 1; while (k < n) k++; r.push(k); return r; }
    export function counted(n) { return runs(n | 0)[0]; }
    /** @param {int32} n @returns {number} */
    export function stepped(n) { /** @type {int32} */ let k = n; const a = ++k; const b = k--; --k; k++; return a * 10 + b + k; }
    /** @param {int32} n @returns {number} */
    export function down(n) { /** @type {uint8} */ let k = n; while (k > 3) k--; return k; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("steps.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>The argument as the parameter takes it: a JSDoc int32 or an <c>n | 0</c> one is an int.</summary>
  private static object[] Typed(string function, int value)
    => [_imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.I32 ? (object)value : (double)value];

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a counter stepped to a byte, to the largest byte and
  /// not at all; prefix and postfix increments and decrements inside an expression and as statements, of a
  /// negative value and next to the largest int32; a stated byte stepped down.
  /// </summary>
  [TestCase("counted", 5, 5.0)]
  [TestCase("counted", 255, 255.0)]
  [TestCase("counted", 0, 1.0)]
  [TestCase("stepped", 3, 47.0)]
  [TestCase("stepped", -1, -1.0)]
  [TestCase("stepped", 2147483646, 25769803763.0)]
  [TestCase("down", 200, 3.0)]
  [TestCase("down", 0, 0.0)]
  public void AStatedLocalStepped_KeepsItsType(string function, int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundaries just outside: a run of 256 into the byte list and a step past the largest int32 are node's values, as JSDoc
  /// states a hint (#2569).
  /// </summary>
  [TestCase("counted", 256, 256.0)]
  [TestCase("stepped", 2147483647, 25769803775.0)]
  public void AStepPastTheStatedType_IsNodes(string function, int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path: with --jsdoc-contracts the same steps trap where node keeps the value, the deviation <c>js-stated-integer</c>
  /// names.
  /// </summary>
  [TestCase("counted", 256)]
  [TestCase("stepped", 2147483647)]
  public void AStepPastTheStatedContract_Traps(string function, int argument) {
    var contracted = JavaScriptFrontend.Import("steps.mjs", Source, contracts: true);
    var given = new[] { contracted.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.I32 ? (object)argument : (double)argument };
    Assert.That(() => IrInterpreter.Call(contracted.Module!, function, given),
      Throws.InstanceOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IntegerOverflow));
    Assert.That(contracted.Caveats.Select(caveat => caveat.Id), Does.Contain(JavaScriptFrontend.StatedInteger));
  }

  /// <summary>Equivalence: a local without JSDoc stepped is the double it was, as node computes it past 2^31.</summary>
  [Test]
  public void AnUnstatedLocalStepped_StaysADouble() {
    var result = JavaScriptFrontend.Import("m.mjs", "/** @param {int32} n @returns {number} */ export function f(n) { let k = n; k++; return k; }");
    var module = result.Module!;
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [2147483647])), Is.EqualTo(2147483648.0));
  }

}
