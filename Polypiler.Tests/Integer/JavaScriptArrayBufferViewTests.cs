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
/// A <c>const</c> of <c>new ArrayBuffer(n)</c> that only <c>new DataView</c> reads is n bytes the views read and write, and a
/// DataView index that is a double is what ToIndex makes of it (#2530; ECMA-262 §25.3.2.1, §7.1.22). The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptArrayBufferViewTests {

  private const string Source = """
    /** @param {int32} n */
    export function bytes(n) {
      const out = [];
      const buffer = new ArrayBuffer(8);
      const view = new DataView(buffer);
      view.setFloat64(0, n + 0.5, true);
      for (let i = 0; i < 8 && out.length < 8; ++i) out.push(view.getUint8(i));
      return out[0] + out[6] * 256 + out[7] * 65536;
    }
    /** @param {int32} n */
    export function word(n) {
      const buffer = new ArrayBuffer(4);
      const view = new DataView(buffer);
      view.setUint32(0, n);
      let f = 1.7;
      const g = 0 / 0;
      return view.getUint8(f) * 1000 + view.getUint8(g) + view.getUint8(3) * 1000000;
    }
    /** @param {int32} n */
    export function past(n) {
      const buffer = new ArrayBuffer(4);
      const view = new DataView(buffer);
      let at = n + 0.5;
      return view.getUint8(at);
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("buffers.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the bytes of a double written little-endian and read back by a counter that is
  /// a double, a word written big-endian read at a fraction, at NaN and at the last byte, and an index just inside.
  /// </summary>
  [TestCase("bytes", 0, 4186112.0)]
  [TestCase("bytes", -3, 12583936.0)]
  [TestCase("word", 5, 5000000.0)]
  [TestCase("word", -3, 253255255.0)]
  [TestCase("word", 0x12345678, 120052018.0)]
  [TestCase("past", 0, 0.0)]
  public void View_IsWhatNodeGives(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Boundary: an index past the end, or below zero once its fraction is dropped, throws as JavaScript's RangeError does.</summary>
  [TestCase(5)]
  [TestCase(-3)]
  public void IndexOutside_Throws(int argument)
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, "past", [argument]), Throws.Exception);

  /// <summary>
  /// Error paths: a buffer a typed array shares from an offset (#2926), one read as an array, one in a <c>let</c> and one a nested function reads are
  /// refused, as is a DataView index that is no number.
  /// </summary>
  [TestCase("const buffer = new ArrayBuffer(4); const view = new DataView(buffer); const b = new Uint8Array(buffer, 1); return view.getUint8(0) + b[0];", "new ArrayBuffer")]
  [TestCase("const buffer = new ArrayBuffer(4); const view = new DataView(buffer); return view.getUint8(0) + buffer.byteLength;", "new ArrayBuffer")]
  [TestCase("let buffer = new ArrayBuffer(4); const view = new DataView(buffer); return view.getUint8(0);", "new ArrayBuffer")]
  [TestCase("const buffer = new ArrayBuffer(4); const view = new DataView(buffer); const f = () => buffer; return view.getUint8(0);", "new ArrayBuffer")]
  [TestCase("const buffer = new ArrayBuffer(4); const view = new DataView(buffer); return view.getUint8('1');", "a DataView index that is no number")]
  public void AnyOtherBuffer_IsRefused(string body, string expected) {
    var result = JavaScriptFrontend.Import("m.mjs", $$"""
      /** @param {int32} n */
      export function f(n) { {{body}} }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains(expected));
  }
}
