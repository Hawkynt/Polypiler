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
/// A JSDoc integer type of a parameter of a function only the file calls is a hint (#2450, ADR 0300): the parameter holds
/// what the calls pass, as JavaScript passes any Number. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedParameterHintTests {

  private const string Source = """
    class Mixer {
      /** @param {uint8} x @param {uint8} y @returns {uint8} */
      _maj8(x, y) { const a = x & 0xFF; const b = y & 0xFF; return (a ^ b) & 0xFF; }
      run(v) { return this._maj8(v * 1000, v); }
    }
    /** @param {uint8} x @returns {number} */
    function bump(x) { return x + 1; }
    /** @param {uint8} x @returns {number} */
    function small(x) { return x + 1; }
    /** @param {uint8} x @returns {number} */
    export function stated(x) { return x * 2; }
    export function mix(v) { return new Mixer().run(v); }
    export function grow(v) { return bump(v * 100); }
    export function fits() { return small(7) + small(255); }
    export function outer(v) { return stated(v); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("hint.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Run(string function, params object[] arguments) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted));
    return interpreted;
  }

  /// <summary>
  /// Happy path and boundaries: a method that states bytes and masks them itself takes the 32-bit words the file
  /// passes - a word just past a byte, a negative one and a small one.
  /// </summary>
  [TestCase(3.0, 187.0)]
  [TestCase(300.0, 204.0)]
  [TestCase(-1.0, 231.0)]
  public void CoercedOnlyMethodParameter_TakesTheWords(double value, double expected)
    => Assert.That(Run("mix", value), Is.EqualTo(expected));

  /// <summary>Equivalence classes: a parameter used in arithmetic holds the double the call passes, a fraction and a negative one as well.</summary>
  [TestCase(3.0, 301.0)]
  [TestCase(-5.0, -499.0)]
  [TestCase(0.5, 51.0)]
  public void ArithmeticParameter_HoldsWhatIsPassed(double value, double expected)
    => Assert.That(Run("grow", value), Is.EqualTo(expected));

  /// <summary>Boundary: calls that pass only values within the stated type, 255 among them, keep it.</summary>
  [Test]
  public void ArgumentsWithinTheType_KeepIt() {
    Assert.That(Run("fits"), Is.EqualTo(264.0));
    Assert.That(Function("small").Parameters[0].Type, Is.EqualTo(IrType.U8));
    Assert.That(Function("bump").Parameters[0].Type, Is.EqualTo(IrType.F64));
  }

  /// <summary>
  /// Equivalence class: an exported function the file passes more than it states holds that as well - a caller from outside
  /// passes what the stated type holds, which the wider parameter holds too.
  /// </summary>
  [TestCase(7.0, 14.0)]
  [TestCase(300.0, 600.0)]
  public void ExportedFunction_HoldsWhatTheFilePasses(double value, double expected)
    => Assert.That(Run("outer", value), Is.EqualTo(expected));

  /// <summary>Boundary: a literal just below the stated type is what the parameter holds, -1 doubled is -2 as in node.</summary>
  [Test]
  public void LiteralPastTheType_IsHeld() {
    var result = JavaScriptFrontend.Import("m.mjs", "/** @param {uint8} b @returns {number} */ function byte(b) { return b * 2; } export function f() { return byte(-1); }");
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(-2.0));
  }

  /// <summary>Error path: with JSDoc types as contracts the stated type is kept, and a call past it traps or is refused.</summary>
  [Test]
  public void Contracts_KeepTheStatedType() {
    var result = JavaScriptFrontend.Import("hint.mjs", Source, contracts: true);
    Assert.That(result.Module!.Functions.Single(function => function.Name == "stated").Parameters[0].Type, Is.EqualTo(IrType.U8));
    Assert.That(result.Module!.Functions.Single(function => function.Name == "bump").Parameters[0].Type, Is.EqualTo(IrType.U8));
    Assert.That(() => IrInterpreter.Call(result.Module!, "outer", [300.0]), Throws.Exception);
    Assert.That(() => IrInterpreter.Call(result.Module!, "grow", [3.0]), Throws.Exception);
    Assert.That(JavaScriptFrontend.Import("m.mjs", "/** @param {uint8} b @returns {number} */ function byte(b) { return b * 2; } export function f() { return byte(-1); }", contracts: true)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("where uint8 is expected"));
  }

  /// <summary>The widened parameter says why it is wider than JSDoc states.</summary>
  [Test]
  public void Widening_IsExplained() {
    Assert.That(_imported.Explanations.Where(explanation => explanation is { Function: "bump", Role: "parameter" }).Select(explanation => explanation.Evidence),
      Is.EqualTo(new[] { "@param {uint8} as a hint, widened to what the calls of the file pass" }));
  }

  /// <summary>Boundary: a call that leaves an argument out and one that passes more than the type; undefined is 0 under the mask.</summary>
  [TestCase(3.0, 48056.0)]
  [TestCase(-1.0, 71448.0)]
  [TestCase(0.5, 62708.0)]
  public void LeftOutAndWider_AreBothTaken(double value, double expected) {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {uint8} a @param {uint8} b @returns {number} */
      function pack(a, b) { return ((a & 0xFF) << 8) | (b & 0xFF); }
      export function omitted(v) { return pack(v * 1000) + pack(v, v * 1000); }
      """);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "omitted", [value])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundary: a spread gives the parameters behind it the elements of its Array (#2507), beside a wider call of the same function;
  /// the inference ends, and node's value comes out where the wider argument fits the stated byte.
  /// </summary>
  [Test]
  public void SpreadAndWiderCall_Terminate() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {uint8} b0 @param {uint8} b1 @returns {uint32} */
      function pack(b0, b1) { return (((b0 & 0xFF) << 8) | (b1 & 0xFF)) >>> 0; }
      export function f(v) { return pack(...[v, 2]) + pack(v * 1000, v); }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [0.0])), Is.EqualTo(2.0));
  }

  private static IrFunction Function(string name) => _imported.Module!.Functions.Single(function => function.Name == name);

}
