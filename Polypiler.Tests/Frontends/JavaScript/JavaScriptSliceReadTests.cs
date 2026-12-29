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
/// <c>slice</c> of a parameter is a read (#3542): ECMA-262 §23.1.3.28 reads the receiver's length and elements and writes only the
/// new Array. A function that only reads a parameter of wider integers takes a copy of an Array of narrower ones (#2519), as ml-kem's
/// <c>_concat(z, …)</c> takes the bytes of <c>z</c> where a hash of <c>OpCodes.And32</c> made its parameter one of <c>uint32</c>.
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSliceReadTests {

  private const string Wide = """
    /** @param {int32} a @param {int32} b @returns {uint32} */ function And32(a, b) { return (a & b) >>> 0; }
    /** @param {uint8[]} data @returns {uint8[]} */
    function hash(data) { /** @type {uint8[]} */ const h = new Array(2); for (let i = 0; i < 2; i++) h[i] = And32(i * 17 + data.length, 0xFF); return h; }
    """;

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("slice.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes in the interpreter and in C#: the shape of ml-kem, <c>slice()</c> of the empty
  /// Array, <c>slice(-1)</c> and <c>slice(0, 1)</c>, and <c>slice</c> beside an element read and the length. The narrower Array is
  /// <c>k.slice(-2)</c> of a stated parameter nothing in the file decides.
  /// </summary>
  [TestCase("const o = a.slice(); for (let i = 0; i < b.length; i++) o.push(b[i]); return o.length * 1000 + o[0];", new byte[] { 7, 9 }, 4007.0)]
  [TestCase("const o = a.slice(); return o.length;", new byte[0], 0.0)]
  [TestCase("const o = a.slice(-1); return o[0];", new byte[] { 7, 9 }, 9.0)]
  [TestCase("const o = a.slice(0, 1); return o.length * 10 + o[0];", new byte[] { 7, 9 }, 17.0)]
  [TestCase("const o = a.slice(); return o[0] + a[1] + a.length;", new byte[] { 7, 9 }, 18.0)]
  public void ANarrowerArray_IntoASlicedParameter_IsCopied(string body, byte[] bytes, double expected) {
    var module = Imported(Wide + $$"""
      /** @param {uint8[]} a @param {uint8[]} b @returns {number} */
      function cat(a, b) { {{body}} }
      /** @param {uint8[]} k @returns {number} */
      export function f(k) { /** @type {uint8[]} */ const z = k.slice(-2); return cat(hash(k), z) * 0 + cat(z, hash(k)); }
      """);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [bytes])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [bytes])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence class: <c>slice</c> beside a write of an element, or beside <c>fill</c>, which writes the receiver. The function is
  /// copied for each type of Array it is called with, so the write reaches the caller's own Array and no copy is made; node's value.
  /// </summary>
  [TestCase("const o = a.slice(); a[0] = 1; return o[0];")]
  [TestCase("const o = a.slice(); a.fill(0); return o[0];")]
  public void AParameterAlsoWritten_IsWrittenInTheCopyOfItsType(string body) {
    var module = Imported(Wide + $$"""
      /** @param {uint8[]} a @returns {number} */
      function cat(a) { {{body}} }
      /** @param {uint8[]} k @returns {number} */
      export function f(k) { /** @type {uint8[]} */ const z = k.slice(-1); return cat(hash(k)) + cat(z); }
      """);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [new byte[] { 7, 9 }])), Is.EqualTo(11.0));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [new byte[] { 7, 9 }])), Is.EqualTo(11.0));
  }

}
