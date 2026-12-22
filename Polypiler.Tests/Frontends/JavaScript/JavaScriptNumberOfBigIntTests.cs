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
/// <c>Number(b)</c> of a <c>BigInt</c> (#2430): ECMA-262 §21.1.1.1 gives the Number nearest the integer, ties to even, which
/// is a double; of a BigInt proven a 32-bit integer - <c>x &amp; m</c> of a mask, <c>BigInt.asUintN(32, x)</c>,
/// <c>asIntN(16, x)</c> - it is that integer exactly, which is the integer type. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNumberOfBigIntTests {

  private const string Source = """
    function low(x) { return Number(x & 0xFFFFFFFFn); }
    function cut(x) { return Number(BigInt.asUintN(32, x)); }
    function signed(x) { return Number(BigInt.asIntN(16, x)); }
    function far(x) { return Number(x); }
    export function masked(n) { const x = BigInt(n) * 1000003n * 1000003n * 1000003n; return low(x) * 4 + cut(x) + signed(x); }
    export function rounding(n) { return far(9007199254740992n + BigInt(n)) - 9007199254740992; }
    export function wide(n) { return far(BigInt(n) * 1000003n * 1000003n * 1000003n); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("numbers.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a masked BigInt, one cut by asUintN and by asIntN, of 0, of 1, of a
  /// negative one and of 2^32 - 1; 2^53 + 1 rounding down to 2^53 and 2^53 + 3 up to 2^53 + 4, ties to even; a product past 2^64.
  /// </summary>
  [TestCase("masked", 0.0, 0.0)]
  [TestCase("masked", 1.0, 2919451938.0)]
  [TestCase("masked", -1.0, 18555384542.0)]
  [TestCase("masked", 4294967295.0, 18555384542.0)]
  [TestCase("rounding", 0.0, 0.0)]
  [TestCase("rounding", 1.0, 0.0)]
  [TestCase("rounding", 2.0, 2.0)]
  [TestCase("rounding", 3.0, 4.0)]
  [TestCase("rounding", -1.0, -1.0)]
  [TestCase("wide", 3.0, 3000027000081000000.0)]
  [TestCase("wide", 4294967295.0, 4.295005949821619e+27)]
  public void NumberOfABigInt_IsTheNearestNumber(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: a BigInt proven a 32-bit integer is that integer type, one of no bound a double.</summary>
  [TestCase("low", "u32")]
  [TestCase("cut", "u32")]
  [TestCase("signed", "i16")]
  [TestCase("far", "f64")]
  public void NumberOfABigInt_IsTypedByItsRange(string function, string type)
    => Assert.That(_imported.Module!.Functions.Single(candidate => candidate.Name == function).ReturnType.ToString(), Is.EqualTo(type));

}
