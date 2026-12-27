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
/// Typed arrays over a <c>const</c> of <c>new ArrayBuffer(n)</c> share its bytes (#2926; ECMA-262 §23.2.5.1.3, §25.1.3.15 and
/// §25.1.3.18): a <c>Uint8Array</c> is the bytes, any other loads and stores its elements in little-endian order, and its length
/// is the bytes by the width. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptTypedArrayOverBufferTests {

  private const string Source = """
    /** @param {number} value @param {int32} at @returns {number} */
    export function bytes(value, at) {
      const buffer = new ArrayBuffer(8);
      new Float64Array(buffer)[0] = value;
      const view = new Uint8Array(buffer);
      return view[at];
    }
    /** @param {int32} lo @param {int32} hi @returns {number} */
    export function words(lo, hi) {
      const buffer = new ArrayBuffer(8);
      /** @type {uint32[]} */
      const w = new Uint32Array(buffer);
      /** @type {float64[]} */
      const d = new Float64Array(buffer);
      w[0] = lo;
      w[1] = hi;
      return d[0] + w.length * 1000 + d.length;
    }
    /** @param {int32} k @returns {number} */
    export function narrow(k) {
      const buffer = new ArrayBuffer(4);
      const b = new Uint8Array(buffer);
      const s = new Int16Array(buffer);
      const f = new Float32Array(buffer);
      b[0] = k;
      b[1] = 0x80;
      const x = s[0];
      s[1] = -2;
      return x * 1000 + b[3] + (f[0] === f[0] ? 0 : 1) + new Int8Array(buffer)[2];
    }
    /** @param {number} v @returns {number} */
    export function single(v) {
      const buffer = new ArrayBuffer(4);
      const f = new Float32Array(buffer);
      f[0] = v;
      return new Uint32Array(buffer)[0] + new Uint16Array(buffer)[1] * 0;
    }
    /** @param {int32} k @returns {bigint} */
    export function big(k) {
      const buffer = new ArrayBuffer(16);
      const u = new BigUint64Array(buffer);
      new Int32Array(buffer)[3] = k;
      u[0] = -1n;
      return u[1] + new BigInt64Array(buffer)[0];
    }
    /** @param {int32} k @returns {number} */
    export function signed(k) {
      const buffer = new ArrayBuffer(2);
      const i = new Int8Array(buffer);
      i[1] = k;
      return new Uint8Array(buffer)[1] + i[1] * 1000;
    }
    /** @param {int32} at @returns {number} */
    export function past(at) {
      const buffer = new ArrayBuffer(8);
      const w = new Uint32Array(buffer);
      return w[at];
    }
    /** @param {int32} at @returns {number} */
    export function store(at) {
      const buffer = new ArrayBuffer(8);
      const w = new Uint32Array(buffer);
      w[at] = 3;
      return w[0] * 10 + w[1];
    }
    /** @param {int32} n @returns {number} */
    export function sized(n) {
      const buffer = new ArrayBuffer(n);
      const w = new Uint32Array(buffer);
      return w.length;
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("views.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static void AssertBoth(string function, object[] arguments, object expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, arguments), Is.EqualTo(expected), "interpreter");
    Assert.That(_compiled.Method(function).Invoke(null, arguments), Is.EqualTo(expected), "C#");
  }

  /// <summary>Happy path and boundaries: the bytes of a double written through a Float64Array, the first and the last.</summary>
  [TestCase(1.5, 0, 0.0)]
  [TestCase(1.5, 6, 248.0)]
  [TestCase(1.5, 7, 63.0)]
  [TestCase(-0.1, 0, 154.0)]
  [TestCase(-0.1, 7, 191.0)]
  public void ADoubleWritten_IsReadAsItsBytes(double value, int at, double expected) => AssertBoth("bytes", [value, at], expected);

  /// <summary>Equivalence class: two words written through a Uint32Array read as one double, and the length of each view.</summary>
  [TestCase(0, 1072693248, 2002.0)]
  [TestCase(-1, 1072693247, 2002.0)]
  [TestCase(0, 0, 2001.0)]
  public void TwoWordsWritten_AreReadAsADouble(int lo, int hi, double expected) => AssertBoth("words", [lo, hi], expected);

  /// <summary>Equivalence classes: bytes read as a signed half word, a half word written read as bytes and as a signed byte.</summary>
  [TestCase(7, -32760746.0)]
  [TestCase(200, -32567746.0)]
  public void NarrowElements_ShareTheBytes(int k, double expected) => AssertBoth("narrow", [k], expected);

  /// <summary>Boundaries: a signed byte written as -1 and as 130, which wraps, read as it and as the unsigned byte.</summary>
  [TestCase(-1, -745.0)]
  [TestCase(130, -125870.0)]
  public void ASignedByteWritten_IsItsByte(int k, double expected) => AssertBoth("signed", [k], expected);

  /// <summary>Equivalence class: a binary32 element rounds what it stores, read back as its bits.</summary>
  [TestCase(1.0, 1065353216.0)]
  [TestCase(0.1, 1036831949.0)]
  public void ASingleWritten_IsReadAsItsBits(double v, double expected) => AssertBoth("single", [v], expected);

  /// <summary>Equivalence class: 64-bit elements, signed and unsigned, beside a 32-bit one.</summary>
  [TestCase(1, "4294967295")]
  [TestCase(-1, "18446744069414584319")]
  public void BigIntElements_ShareTheBytes(int k, string expected)
    => Assert.That(IrInterpreter.Call(_imported.Module!, "big", [k])!.ToString(), Is.EqualTo(expected));

  /// <summary>Boundaries: the last element is read; one past it traps, where JavaScript reads undefined (caveat js-oob-read).</summary>
  [Test]
  public void AnElementPastTheEnd_Traps() {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "past", [1])), Is.EqualTo(0.0));
    Assert.That(() => IrInterpreter.Call(_imported.Module!, "past", [2]), Throws.Exception);
  }

  /// <summary>
  /// Boundaries: an index whose byte position is past the int32 - 2^30 times 4 is 2^32, which wraps to 0 - names no element
  /// either: it traps and never reads or writes the first one.
  /// </summary>
  [TestCase("past", 1 << 29)]
  [TestCase("past", 1 << 30)]
  [TestCase("past", -1)]
  [TestCase("past", int.MinValue)]
  [TestCase("store", 2)]
  [TestCase("store", 1 << 30)]
  [TestCase("store", int.MinValue)]
  public void AnIndexWhoseBytePositionWraps_Traps(string function, int at) {
    Assert.That(() => IrInterpreter.Call(_imported.Module!, function, [at]), Throws.Exception, "interpreter");
    Assert.That(() => _compiled.Method(function).Invoke(null, [at]), Throws.Exception, "C#");
  }

  /// <summary>Boundaries: a buffer of whole elements, none among them, has its length; any other throws, as node's RangeError.</summary>
  [TestCase(0, 0.0)]
  [TestCase(4, 1.0)]
  [TestCase(12, 3.0)]
  public void ABufferOfWholeElements_HasItsLength(int n, double expected) => AssertBoth("sized", [n], expected);

  /// <summary>Error path: a buffer whose length is no multiple of the width, a RangeError in JavaScript (ECMA-262 §23.2.5.1.3).</summary>
  [TestCase(1)]
  [TestCase(3)]
  [TestCase(7)]
  public void ABufferOfAPartOfAnElement_Throws(int n) {
    Assert.That(() => IrInterpreter.Call(_imported.Module!, "sized", [n]), Throws.Exception, "interpreter");
    Assert.That(() => _compiled.Method("sized").Invoke(null, [n]), Throws.Exception, "C#");
  }

  /// <summary>Error paths: a typed array over a part of the buffer, in a let, handed on, or written by a compound assignment is refused.</summary>
  [TestCase("const buffer = new ArrayBuffer(8); const w = new Uint32Array(buffer, 4, 1); return w[0];", "new ArrayBuffer")]
  [TestCase("const buffer = new ArrayBuffer(8); let w = new Uint32Array(buffer); return w[0];", "in a variable that is not const")]
  [TestCase("const buffer = new ArrayBuffer(8); const w = new Uint32Array(buffer); return g(w);", "the typed array 'w' over an ArrayBuffer used other than for its elements")]
  [TestCase("const buffer = new ArrayBuffer(8); return g(new Uint32Array(buffer));", "over an ArrayBuffer used other than for its elements")]
  [TestCase("const buffer = new ArrayBuffer(8); const w = new Uint32Array(buffer); w[0] += 1; return w[0];", "a compound assignment of an element of a typed array over an ArrayBuffer")]
  [TestCase("const buffer = new ArrayBuffer(8); const w = new Uint32Array(buffer); return w.byteLength;", "w.byteLength")]
  [TestCase("const buffer = new ArrayBuffer(7); const w = new Uint32Array(buffer); return w.length;", "a Uint32Array over an ArrayBuffer of 7 bytes")]
  [TestCase("const buffer = new ArrayBuffer(7); return new Float64Array(buffer)[0];", "a Float64Array over an ArrayBuffer of 7 bytes")]
  [TestCase("const buffer = new ArrayBuffer(n); return new Float64Array(buffer)[0];", "a Float64Array read at once over an ArrayBuffer of a length that is no literal")]
  [TestCase("const buffer = new ArrayBuffer(8); const a = new Uint8Array(buffer); const b = new Uint8Array(buffer); return a === b ? 1 : 0;", "a comparison of a typed array over an ArrayBuffer by identity")]
  [TestCase("const buffer = new ArrayBuffer(8); const a = new Uint8Array(buffer); return a !== new Uint8Array(buffer) ? 1 : 0;", "a comparison of a typed array over an ArrayBuffer by identity")]
  public void AnyOtherUse_IsRefused(string body, string expected) {
    var result = JavaScriptFrontend.Import("m.mjs", $$"""
      /** @param {uint32[]} a @returns {number} */
      function g(a) { return a[0]; }
      /** @param {int32} n @returns {number} */
      export function f(n) { {{body}} }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains(expected),
      string.Join("; ", result.Diagnostics));
  }
}
