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
/// <c>const [a, , b] = s</c> (#2524; ECMA-262 §14.3.3): the array evaluated once, every name a local with the element at its
/// place, read as <c>s[i]</c> reads it. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptArrayDestructuringTests {

  private const string Source = """
    function bytes(w) { return [(w >>> 24) & 255, (w >>> 16) & 255, (w >>> 8) & 255, w & 255]; }
    function take(c) { c[0]++; return [c[0], 5]; }
    /** @param {int32} n */
    export function literal(n) { const [a, b, c] = [n, n * 2, 7]; return a + b * 10 + c * 100; }
    /** @param {int32} n */
    export function word(n) { const [a, b, c, d] = bytes(n); return ((a ^ d) << 8) | (b + c); }
    /** @param {int32} n */
    export function once(n) { const c = new Int32Array(1); c[0] = n; const [a, b] = take(c); return a + b * 10 + c[0] * 100; }
    /** @param {int32} n */
    export function typed(n) { const [x, , z] = new Uint8Array([n, 2, 300]); return x + z * 1000; }
    /** @param {int32} n */
    export function list(n) { const l = []; for (let i = 0; i < n; ++i) l.push(i * 3 + 1); const [p, q] = l; return p + q * 10; }
    /** @param {int32} n */
    export function kinds(n) { const s = [n, 4]; let [u, v] = s; u += v; var [w] = s; return u * 100 + v * 10 + w; }
    /** @param {int32} n */
    export function nested(n) { const f = (m) => { const [a, b] = [m, m + 1]; return a * b; }; return f(n) + f(1); }
    /** @param {int32} n */
    export function exact(n) { const [a, b] = [n, 2]; return a - b; }
    /** @param {int32} n */
    export function shorter(n) { const [a] = [n, 2]; return a; }
    /** @param {int32} n */
    export function longer(n) { const [a, b, c] = [n, 2]; return a + b + c; }
    function pht(x, y) { return [(2 * x + y) & 255, (x + y) & 255]; }
    /** @param {int32} n */
    export function swap(n) { let a = n, b = 7; [a, b] = [b, a]; return a * 1000 + b; }
    /** @param {int32} n */
    export function rounds(n) { let a = n & 255, b = 3; for (let i = 0; i < 4; ++i) [a, b] = pht(a, b); return a * 256 + b; }
    /** @param {int32} n */
    export function hole(n) { let a = 0, c = 0; [a, , c] = [n, 5, 9]; return a + c * 10; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("destructure.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: an assignment - a swap, the result of a call in a loop, a hole - as well as a declaration of a literal, the result of a call - evaluated once - a typed array with a hole, a list,
  /// <c>let</c> and <c>var</c> as well as <c>const</c>, and the declaration in a nested function; boundaries: a pattern as long as
  /// the array and one shorter.
  /// </summary>
  [TestCase("literal", 0, 700.0)]
  [TestCase("literal", -3, 637.0)]
  [TestCase("word", 0, 0.0)]
  [TestCase("word", -3, 1022.0)]
  [TestCase("word", 0x12345678, 27274.0)]
  [TestCase("once", 0, 151.0)]
  [TestCase("once", -3, -152.0)]
  [TestCase("typed", 0, 44000.0)]
  [TestCase("typed", -3, 44253.0)]
  [TestCase("list", 2, 41.0)]
  [TestCase("list", 5, 41.0)]
  [TestCase("kinds", 0, 440.0)]
  [TestCase("kinds", -3, 137.0)]
  [TestCase("nested", 0, 2.0)]
  [TestCase("nested", 5, 32.0)]
  [TestCase("exact", 5, 3.0)]
  [TestCase("shorter", 5, 5.0)]
  [TestCase("swap", 0, 7000.0)]
  [TestCase("swap", -3, 6997.0)]
  [TestCase("rounds", 0, 16167.0)]
  [TestCase("rounds", 5, 59792.0)]
  [TestCase("rounds", 300, 6083.0)]
  [TestCase("hole", 5, 95.0)]
  public void Destructuring_IsWhatNodeGives(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundary: a pattern longer than the array, or a list shorter than the pattern, reads past the end as <c>s[i]</c> does, where
  /// JavaScript gives undefined and the sum NaN: the read traps, as the js-oob-read note says.
  /// </summary>
  [TestCase("longer", 0)]
  [TestCase("list", 1)]
  public void PastTheEnd_TrapsAsAnElementReadDoes(string function, int argument)
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, function, [argument]), Throws.Exception);

  /// <summary>
  /// Error paths: a default, a rest element and a nested pattern are refused, and so is a string, which is taken apart by code
  /// points. An assignment to a constant or to a name nothing declares is refused as well.
  /// </summary>
  [TestCase("const [a = 1] = s;", "a default in a destructuring")]
  [TestCase("const [a, ...r] = s;", "a rest element in a destructuring")]
  [TestCase("const [[a]] = [s];", "a nested destructuring")]
  [TestCase("const [a] = 'xy';", "a destructuring of")]
  [TestCase("let a = 0; [a = 1] = s;", "a default in a destructuring")]
  [TestCase("let a = 0; [a] = 'xy';", "a destructuring of")]
  [TestCase("const a = 0; [a] = s;", "an assignment to the constant a")]
  [TestCase("[z] = s;", "an assignment to z, which is not declared")]
  [TestCase("let a = 0; const t = ([a] = s);", "an assignment inside an expression")]
  public void UnsupportedPattern_IsRefused(string declaration, string expected) {
    var result = JavaScriptFrontend.Import("m.mjs", $$"""
      /** @param {int32} n */
      export function f(n) { const s = [n, 2]; {{declaration}} return 1; }
      """);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(expected));
  }

  /// <summary>Equivalence class: the names a pattern declares clash with others as any declared name does.</summary>
  [Test]
  public void NameDeclaredTwice_IsRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {int32} n */
      export function f(n) { const a = n; const [a] = [n]; return a; }
      """);
    Assert.That(result.Module, Is.Null);
  }
}
