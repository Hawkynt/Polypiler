using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Integer;

/// <summary>
/// A call of a small bitwise helper keeps the range of its arguments at that call (#2608): <c>OpCodes.Xor32(a, b)</c>, which returns
/// <c>(a ^ b) &gt;&gt;&gt; 0</c>, of two bytes is a byte, so that a byte array it is stored into stays one of bytes where JSDoc
/// types are hints, as <c>aead/knot-aead.js</c> stores into its state. <c>x &gt;&gt;&gt; 0</c> of an integer that is never
/// negative is that integer. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptHelperRangeTests {

  private const string Source = """
    const O = {
      Xor32: function (a, b) { return (a ^ b) >>> 0; },
      Or32: function (a, b) { return (a | b) >>> 0; },
      Half: function (a) { return a >>> 1; },
      Noisy: function (a, b) { const c = a ^ b; return c >>> 0; }
    };
    function and(a, b) { return (a & b) >>> 0; }
    /** @param {uint8} a @param {uint8} b @returns {number} */
    export function bytes(a, b) { return O.Xor32(a, b); }
    /** @param {uint8} a @param {uint8} b @returns {number} */
    export function ored(a, b) { return O.Or32(a, 0x0F) + O.Or32(b, 1); }
    /** @param {uint32} w @returns {number} */
    export function masked(w) { return and(w, 0xFF); }
    /** @param {uint8} a @param {uint32} w @returns {number} */
    export function word(a, w) { return O.Xor32(a, w); }
    /** @param {uint8} a @returns {number} */
    export function shifted(a) { return O.Half(a); }
    /** @param {uint8} a @param {uint8} b @returns {number} */
    export function statement(a, b) { return O.Noisy(a, b); }
    /** @param {uint8} a @param {number} d @returns {number} */
    export function double(a, d) { return O.Xor32(a, d); }
    /** @param {uint8[]} k @returns {number} */
    export function stored(k) { /** @type {uint8[]} */ const t = Array.from(k); t[0] = O.Xor32(t[0], t[1]); return t[0] + t.length * 1000; }
    /** @param {uint8[]} k @param {uint32} w @returns {number} */
    export function wide(k, w) { /** @type {uint8[]} */ const t = Array.from(k); t[0] = O.Xor32(t[0], w); return t[0] + t.length * 1000; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("ranges.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static object[] Given(string function, params object[] values) {
    var parameters = _imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters;
    return [.. values.Select((value, index) => value is byte[] bytes ? bytes.ToArray() : System.Convert.ChangeType(value, parameters[index].Type switch {
      { Kind: IrTypeKind.U8 } => typeof(byte),
      { Kind: IrTypeKind.U32 } => typeof(uint),
      _ => typeof(double)
    }, System.Globalization.CultureInfo.InvariantCulture))];
  }

  /// <summary>
  /// Happy path, boundaries (255 and 255, a word of all ones, a shift by 1) and equivalence classes (two bytes, a byte and a literal,
  /// a word masked by a literal, a byte and a word, a helper with a statement, a double argument): node's numbers.
  /// </summary>
  [TestCase("bytes", new object[] { 255, 1 }, 254.0)]
  [TestCase("bytes", new object[] { 255, 255 }, 0.0)]
  [TestCase("ored", new object[] { 240, 254 }, 510.0)]
  [TestCase("masked", new object[] { 0x1234 }, 52.0)]
  [TestCase("word", new object[] { 1, 4294967295 }, 4294967294.0)]
  [TestCase("shifted", new object[] { 255 }, 127.0)]
  [TestCase("statement", new object[] { 170, 85 }, 255.0)]
  [TestCase("double", new object[] { 1, 2.5 }, 3.0)]
  public void ACallOfAHelper_IsNodes(string function, object[] values, double expected) {
    var given = Given(function, values);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, given)), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: Xor32 of two bytes stored into a byte array; of a byte and a word, which widens it.</summary>
  [TestCase("stored", IrTypeKind.U8)]
  [TestCase("wide", IrTypeKind.U32)]
  public void AnArrayTheHelperStoresInto_KeepsTheRangeOfTheCall(string function, IrTypeKind element)
    => Assert.That(_imported.Module!.Functions.Single(candidate => candidate.Name == function).Locals.Single(local => local.Name == "t").Type.Element!.Kind, Is.EqualTo(element));

  /// <summary>Happy path and boundary: the stored byte is node's, and so is the word that widens the array.</summary>
  [TestCase("stored", new byte[] { 255, 15, 3 }, 0u, 3240.0)]
  [TestCase("wide", new byte[] { 255, 15, 3 }, 256u, 3511.0)]
  public void TheStoredValue_IsNodes(string function, byte[] key, uint word, double expected) {
    object[] given = function == "stored" ? [key.ToArray()] : [key.ToArray(), word];
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, given)), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

}
