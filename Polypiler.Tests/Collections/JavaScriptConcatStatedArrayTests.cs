using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// <c>concat</c> of a stated <c>T[]</c> says it is an Array (#2657), as <c>Array.isArray</c> does (#1374): only an Array has the
/// method, so <c>salt.concat(OpCodes.Unpack32BE(blockNum))</c> of <c>kdf/bcrypt-pbkdf.js</c> and the seed setter of
/// <c>random/fcsr.js</c> translate. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptConcatStatedArrayTests {

  private const string Source = """
    class R {
      constructor() { this.lo = 0; }
      /** @param {uint8[]|null} seedBytes */
      set seed(seedBytes) {
        if (!seedBytes || seedBytes.length === 0) { this.lo = -1; return; }
        if (seedBytes.length <= 4) {
          /** @type {uint8[]} */
          const bytes = seedBytes.concat([0, 0, 0, 0].slice(seedBytes.length));
          this.lo = bytes[0] + bytes[1] * 256 + bytes[2] * 65536 + bytes[3] * 16777216;
        } else this.lo = seedBytes[4];
      }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const r = new R(); r.seed = [k & 255, 2]; return r.lo; }
    /** @param {uint8[]} salt @param {number} n @returns {number} */
    export function g(salt, n) { const s = salt.concat([n & 255]); return s.length * 1000 + s[s.length - 1]; }
    /** @param {uint8[]} salt @returns {number} */
    export function h(salt) { return salt.concat([]).length; }
    """;

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("concat.mjs", Source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(string function, params object[] arguments) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, function, arguments));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path and boundary: an exported stated array concatenated, an empty one as well.</summary>
  [TestCase(new byte[] { 1, 2, 3 }, 9.0, 4009.0)]
  [TestCase(new byte[0], 261.0, 1005.0)]
  public void AnExportedStatedArray_IsConcatenated(byte[] salt, double n, double node)
    => Assert.That(Run("g", salt, n), Is.EqualTo(node));

  /// <summary>Boundary: a concatenation with an empty Array keeps the length.</summary>
  [TestCase(new byte[] { 1, 2 }, 2.0)]
  [TestCase(new byte[0], 0.0)]
  public void AConcatenationWithNothing_KeepsTheLength(byte[] salt, double node)
    => Assert.That(Run("h", salt), Is.EqualTo(node));

  /// <summary>Equivalence class: a setter's stated array that may be null, which a call of the file passes as an Array.</summary>
  [TestCase(0.0, 512.0)]
  [TestCase(7.0, 519.0)]
  public void ASettersStatedArray_IsConcatenated(double k, double node)
    => Assert.That(Run("f", k), Is.EqualTo(node));

  /// <summary>Error path: a typed array a call of the file passes has no concat, and stays refused.</summary>
  [Test]
  public void ATypedArrayACallPasses_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("concat.mjs", "/** @param {uint8[]} b @returns {number} */\nfunction k(b) { return b.concat([1]).length; }\n/** @returns {number} */\nexport function m() { return k(new Uint8Array(2)); }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'a call of b.concat' is not supported yet"));
}
