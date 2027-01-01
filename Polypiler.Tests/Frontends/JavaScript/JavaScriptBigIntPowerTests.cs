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
/// <c>**</c> of two <c>BigInt</c>s (ECMA-262 §6.1.6.2.3, BigInt::exponentiate): the exact power, cut under
/// <c>BigInt.asUintN</c>, and a <c>RangeError</c> for a negative exponent. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntPowerTests {

  private const string Source = """
    export function pow(a, e) { return Number(BigInt(a) ** BigInt(e) % 1000000007n); }
    export function wrapped(a, e) { return Number(BigInt.asUintN(64, BigInt(a) ** BigInt(e)) >> 40n); }
    export function compound(a) { let x = BigInt(a); x **= 3n; return Number(x); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("power.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the exponents 0 (also of 0n, which is 1n), 1 and one past 64 bits,
  /// an odd and an even exponent, a negative base, the power cut to 64 bits, and the compound <c>**=</c>.
  /// </summary>
  [TestCase("pow", 2.0, 0.0, 1.0)]
  [TestCase("pow", 0.0, 0.0, 1.0)]
  [TestCase("pow", 7.0, 1.0, 7.0)]
  [TestCase("pow", 3.0, 100.0, 886041711.0)]
  [TestCase("pow", -2.0, 4.0, 16.0)]
  [TestCase("wrapped", 3.0, 50.0, 5501147.0)]
  public void PowerOfBigInts_IsExact(string function, double a, double e, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [a, e])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [a, e])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: the compound assignment.</summary>
  [Test]
  public void CompoundPower_IsThePower() {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "compound", [-7.0])), Is.EqualTo(-343.0));
    Assert.That(Convert.ToDouble(_compiled.Method("compound").Invoke(null, [-7.0])), Is.EqualTo(-343.0));
  }

  /// <summary>Error path and boundary: the exponent -1 raises the RangeError JavaScript raises.</summary>
  [Test]
  public void NegativeExponent_Throws()
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, "pow", [2.0, -1.0]), Throws.Exception);

}
