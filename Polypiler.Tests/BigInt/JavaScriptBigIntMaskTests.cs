using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.BigInt;

/// <summary>
/// <c>x &amp; m</c> of BigInts where <c>m</c> is never negative and below 2^64 lies between 0 and <c>m</c> (#2651), as
/// <c>OpCodes.ToQWord</c> masks any BigInt to 64 bits: ECMA-262 §6.1.6.2.20 ands the two's complements, so the operation is one of
/// the 64-bit type on the operands wrapped into it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntMaskTests {

  private const string Masks = """
    /** @param {BigInt} v @returns {BigInt} */
    function word(v) { return v & 0xFFFFFFFFFFFFFFFFn; }
    /** @param {BigInt} v @returns {BigInt} */
    function low(v) { return 0xFFn & v; }
    /** @param {BigInt} v @returns {BigInt} */
    function same(v) { return v & v; }
    /** @param {number} n @returns {string} */
    export function q(n) { const v = BigInt(n) * 0x1000000000000001n; return word(v).toString() + ',' + low(v).toString() + ',' + (v & 0n).toString() + ',' + ((v & 0xFFFFn) & (v & 0xFFn)).toString(); }
    /** @param {number} n @returns {string} */
    export function r(n) { return same(BigInt(n) * 0x1000000000000001n).toString(); }
    """;

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("masks.mjs", Masks, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string Run(IrModule module, string function, double n) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = (string)IrInterpreter.Call(module, function, [n])!;
    Assert.That(compiled.Method(function).Invoke(null, [n]), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Equivalence classes: the mask on the right is a 64-bit word, a smaller one on the left a 64-bit integer; no mask leaves the BigInt unbounded.</summary>
  [Test]
  public void AMask_BoundsTheResult() {
    var module = Imported();
    IrType Result(string name) => module.Functions.Single(function => function.Name == name).ReturnType;
    Assert.That(new[] { Result("word"), Result("low"), Result("same") }, Is.EqualTo(new[] { IrType.U64, IrType.I64, IrType.BigInt }));
  }

  /// <summary>Happy path and boundaries: 0, a negative value, values past 2^64, the mask 0 and two masks together.</summary>
  [TestCase(0.0, "0,0,0,0")]
  [TestCase(-1.0, "17293822569102704639,255,0,255")]
  [TestCase(255.0, "17293822569102704895,255,0,255")]
  [TestCase(65537.0, "1152921504606912513,1,0,1")]
  public void AMaskedValue_IsNodes(double n, string node)
    => Assert.That(Run(Imported(), "q", n), Is.EqualTo(node));

  /// <summary>Equivalence class: an and of two unbounded values keeps every bit, the sign as well.</summary>
  [TestCase(-3.0, "-3458764513820540931")]
  [TestCase(17.0, "19599665578316398609")]
  public void AnAndWithoutAMask_KeepsTheValue(double n, string node)
    => Assert.That(Run(Imported(), "r", n), Is.EqualTo(node));
}
