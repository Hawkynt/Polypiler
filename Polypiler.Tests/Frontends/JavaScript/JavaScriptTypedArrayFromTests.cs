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
/// <c>Uint8Array.from(a)</c> and the <c>from</c> of every typed array (#2515; ECMA-262 §23.2.2.1): the new typed array of the
/// elements of an Array, a list or a typed array, each converted as a store into it converts it, as <c>new Uint8Array(a)</c> makes
/// it. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptTypedArrayFromTests {

  private const string Source = """
    /** @param {int32} n */
    export function list(n) { const l = [1, 300, -1]; l.push(n); const a = Uint8Array.from(l); return a[0] + a[1] * 1000 + a[2] * 1000000 + a[3] * 1e9; }
    /** @param {int32} n */
    export function typed(n) { const a = new Uint8Array([n, 200]); const b = Int8Array.from(a); const c = Uint16Array.from(b); return b[1] + c[1] * 10 + b[0] * 1e6; }
    /** @param {int32} n */
    export function literal(n) { const e = Uint8Array.from([]); const f = Uint32Array.from([n, -1]); return e.length + f[0] + f[1] * 2; }
    /** @param {int32} n */
    export function count(n) { const l = []; for (let i = 0; i < n; ++i) l.push(i); return Uint8Array.from(l).length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("from.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a list whose numbers wrap past a byte, typed arrays of other elements, the
  /// empty literal and a literal of a word, and a list of no, five and 256 elements.
  /// </summary>
  [TestCase("list", 0, 255044001.0)]
  [TestCase("list", 5, 5255044001.0)]
  [TestCase("list", -2, 254255044001.0)]
  [TestCase("list", 256, 255044001.0)]
  [TestCase("typed", 0, 654744.0)]
  [TestCase("typed", -2, -1345256.0)]
  [TestCase("literal", 0, 8589934590.0)]
  [TestCase("literal", -2, 12884901884.0)]
  [TestCase("count", 0, 0.0)]
  [TestCase("count", 5, 5.0)]
  [TestCase("count", 256, 256.0)]
  public void From_IsWhatNodeMakes(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundary: a field that may be null, as a key before it is set: <c>from</c> copies the array it holds, and of the null, which
  /// JavaScript throws a TypeError for, the copy traps instead of making the empty array the constructor makes.
  /// </summary>
  [Test]
  public void FromOfAFieldThatMayBeNull_CopiesOrTraps() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      class K {
        constructor() { /** @type {uint8[]} */ this.key = null; }
        /** @param {int32} n */
        copy(n) { if (n > 0) this.key = [n, n + 1]; return Uint8Array.from(this.key); }
      }
      /** @param {int32} n */
      export function f(n) { return new K().copy(n)[1]; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [4])), Is.EqualTo(5.0));
    Assert.That(() => IrInterpreter.Call(result.Module!, "f", [0]), Throws.Exception);
  }

  /// <summary>Error path: a mapping function and a value that is no array are refused by name.</summary>
  [TestCase("Uint8Array.from([1, 2], (x) => x * 2)", "Uint8Array.from with 2 arguments")]
  [TestCase("Uint8Array.from('ab')", "Uint8Array.from of string")]
  public void OtherFroms_AreRefused(string call, string expected)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", $"export function f() {{ return {call}.length; }}").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains(expected));

}
