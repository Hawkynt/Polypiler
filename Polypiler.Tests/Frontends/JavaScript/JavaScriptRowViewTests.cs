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
/// Views in an array literal passed where JSDoc states an array of typed arrays that the function reads in place (#3131): the
/// rows' elements and lengths, written by no one, so each view is passed as a copy nobody can tell from it (#2839), as
/// asymmetric/cross.js's <c>CsprngInit(p, [seed], …)</c> passes views. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRowViewTests {

  private const string Source = """
    /** @param {uint8[][]} parts @returns {int32} */
    function total(parts) {
      let s = 0;
      for (let i = 0; i < parts.length; ++i) {
        s = s * 10 + parts[i].length;
        for (let j = 0; j < parts[i].length; ++j) s += parts[i][j];
      }
      return s;
    }
    /** @param {int32} n @returns {uint8[]} */
    function made(n) { const d = new Uint8Array(n); for (let i = 0; i < n; ++i) d[i] = i + 1; return d; }
    /** @param {int32} n @param {int32} from @returns {int32} */
    export function one(n, from) { const d = made(n); return total([d.subarray(from)]); }
    /** @param {int32} n @returns {int32} */
    export function mixed(n) { const d = made(n); return total([d, d.subarray(n > 1 ? 1 : 0, n)]); }
    /** @param {int32} n @returns {int32} */
    export function whole(n) { return total([made(n)]); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("rows.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Call(string function, params object[] arguments) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted), "C#");
    return interpreted;
  }

  /// <summary>Happy path and boundaries: a view of all of it, an empty one, one past its start; arrays of none, one and three elements.</summary>
  [TestCase(0, 0, 0)]
  [TestCase(1, 0, 2)]
  [TestCase(1, 1, 0)]
  [TestCase(3, 0, 9)]
  [TestCase(3, 1, 7)]
  [TestCase(3, 3, 0)]
  public void AViewReadInPlace(int n, int from, int node) => Assert.That(Call("one", n, from), Is.EqualTo(node));

  /// <summary>Equivalence: a typed array beside a view in the literal, and a typed array alone in another call.</summary>
  [TestCase("mixed", 0, 0)]
  [TestCase("mixed", 1, 22)]
  [TestCase("mixed", 3, 97)]
  [TestCase("whole", 0, 0)]
  [TestCase("whole", 3, 9)]
  public void ATypedArrayBesideAView(string function, int n, int node) => Assert.That(Call(function, n), Is.EqualTo(node));

  /// <summary>Error paths: a function that writes an element of a row, or steps one, would write the copy, not the view: refused.</summary>
  [TestCase("parts[0][0] = 9;")]
  [TestCase("parts[0][0]++;")]
  public void ARowWritten_IsRefused(string write) {
    var source = "/** @param {uint8[][]} parts @returns {int32} */ function total(parts) { " + write + " return parts[0].length; }\n"
      + "/** @param {int32} n @returns {int32} */ export function one(n) { const d = new Uint8Array(n + 1); return total([d.subarray(1)]); }";
    Assert.That(JavaScriptFrontend.Import("rows.mjs", source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }

  /// <summary>
  /// Equivalence: rows a plain Array made by pushes reaches as well are lists, and a typed array or a view another place holds enters
  /// such a row as the list of its elements, a copy the reader cannot tell from it - asymmetric/hawk.js's
  /// <c>Shake([hm, seed, Le32(attempt), fresh], …)</c>; none, one and three rounds.
  /// </summary>
  [TestCase(0, 0)]
  [TestCase(1, 282848)]
  [TestCase(6, 594716)]
  public void TypedArraysAmongListRows(int n, int node) {
    const string source = """
      class Sponge {
        constructor() { this.s = 0; }
        /** @param {uint8[]} data */
        Inject(data) { for (let i = 0; i < data.length; ++i) this.s = (this.s * 31 + data[i]) % 1000003; }
      }
      /** @param {uint8[][]} parts @returns {int32} */
      function Shake(parts) { const sc = new Sponge(); for (let i = 0; i < parts.length; ++i) sc.Inject(parts[i]); return sc.s; }
      /** @param {int32} v @returns {uint8[]} */
      function Digest(v) { const out = new Uint8Array(2); out[0] = v & 255; out[1] = (v >>> 8) & 255; return out; }
      /** @param {int32} v @returns {uint8[]} */
      function Le32(v) { const o = []; for (let i = 0; i < 4; ++i) o.push((v >>> (8 * i)) & 255); return o; }
      /** @param {uint8[]} seed @param {int32} n @returns {int32} */
      function sign(seed, n) {
        const hm = Digest(Shake([seed]));
        let r = 0;
        for (let attempt = 0; attempt < n; attempt += 2) r = (r + Shake([hm, seed, Le32(attempt)]) + Shake([hm, seed.subarray(1)])) % 1000003;
        return r;
      }
      /** @param {int32} n @returns {int32} */
      export function run(n) { const seed = new Uint8Array(4); for (let i = 0; i < 4; ++i) seed[i] = i * 7 + n; return sign(seed, n); }
      """;
    var imported = JavaScriptFrontend.Import("listed.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "run", [n])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [n])), Is.EqualTo(node), "C#");
  }

}
