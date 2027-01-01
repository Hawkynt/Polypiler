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
/// <c>BigInt</c> of a string (#2489), StringToBigInt of ECMA-262 §7.1.14: white space around the text is dropped, an empty text is
/// <c>0n</c>, a decimal integer may carry a sign, <c>0x</c>, <c>0o</c> and <c>0b</c> take the digits of their radix without one,
/// and anything else throws the <c>SyntaxError</c> node throws; a BigInt of no bound is written back in any radix. The expected
/// values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntTextTests {

  private const string Source = """
    const MASK = BigInt('0xffffffffffffffff');
    export function literal(n) { return Number(MASK & BigInt(Math.trunc(n))) + Number(BigInt("  -12\n")) + Number(BigInt("")); }
    /** @param {string} s */
    export function parsed(s) { try { return Number(BigInt(s) % 1000000007n); } catch (e) { return -1; } }
    /** @param {string} s */
    export function back(s) { const v = BigInt(s); return v.toString(16) + "|" + v.toString(2) + "|" + v.toString(36) + "|" + v.toString() + "|" + String(v * 3n) + "|" + `${v}` + "|" + v; }
    export function hex(n) { const parts = []; for (let i = 0; i < n; i++) parts.push((i + 10).toString(16)); return Number(BigInt('0x' + parts.join('')) % 1000000007n); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("big.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries, equivalence classes and the error path of a text that is no literal: each radix and case of its
  /// prefix, a sign, white space and line terminators of every kind around the text, an empty text, an integer past 64 bits, a
  /// leading zero; a prefix without digits, a sign before a prefix, a fraction, an exponent, a suffix, a digit outside the radix,
  /// two signs, a separator and a sign alone throw (-1).
  /// </summary>
  [TestCase("0", 0.0)]
  [TestCase("  42 ", 42.0)]
  [TestCase("-17", -17.0)]
  [TestCase("+8", 8.0)]
  [TestCase("0x1F", 31.0)]
  [TestCase("0XfF", 255.0)]
  [TestCase("0o17", 15.0)]
  [TestCase("0b101", 5.0)]
  [TestCase("", 0.0)]
  [TestCase(" \t\n", 0.0)]
  [TestCase("0x", -1.0)]
  [TestCase("-0x1", -1.0)]
  [TestCase("1.5", -1.0)]
  [TestCase("1e3", -1.0)]
  [TestCase("12n", -1.0)]
  [TestCase("ab", -1.0)]
  [TestCase("\u00A0\uFEFF99\u3000", 99.0)]
  [TestCase("123456789012345678901234567890", 197434842.0)]
  [TestCase("0b2", -1.0)]
  [TestCase("--1", -1.0)]
  [TestCase("0x_1", -1.0)]
  [TestCase("+", -1.0)]
  [TestCase("0z1", -1.0)]
  [TestCase("07", 7.0)]
  public void TextAtRunTime_IsTheIntegerNodeParses(string text, double expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, "parsed", [text]), Is.EqualTo(expected));
    Assert.That(_compiled.Method("parsed").Invoke(null, [text]), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: a literal text, which is the literal of its value, and a text the program builds.</summary>
  [TestCase("literal", 5.0, -7.0)]
  [TestCase("hex", 1.0, 10.0)]
  [TestCase("hex", 6.0, 11259375.0)]
  public void Text_IsTheIntegerNodeParses(string function, double argument, double expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, [argument]), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(expected));
  }

  /// <summary>
  /// The way back: a BigInt of no bound written in radix 16, 2 and 36, in decimal by toString, String, a template and a
  /// concatenation, at zero, at a positive and a negative value and past 64 bits.
  /// </summary>
  [TestCase("0", "0|0|0|0|0|0|0")]
  [TestCase("255", "ff|11111111|73|255|765|255|255")]
  [TestCase("-255", "-ff|-11111111|-73|-255|-765|-255|-255")]
  [TestCase("123456789012345678901234567890", "18ee90ff6c373e0ee4e3f0ad2|1100011101110100100001111111101101100001101110011111000001110111001001110001111110000101011010010|byw97um9s91dlz68tsi|123456789012345678901234567890|370370367037037036703703703670|123456789012345678901234567890|123456789012345678901234567890")]
  public void BigIntOfNoBound_IsWrittenAsNodeWritesIt(string text, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, "back", [text]), Is.EqualTo(expected));
    Assert.That(_compiled.Method("back").Invoke(null, [text]), Is.EqualTo(expected));
  }

  /// <summary>Error path: a literal text that is no integer, which JavaScript throws at once, is refused.</summary>
  [Test]
  public void LiteralTextThatIsNoInteger_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("m.mjs", "export function f() { return Number(BigInt('0x')); }").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EndsWith("'BigInt of '0x', which is no integer' is not supported yet"));

}
