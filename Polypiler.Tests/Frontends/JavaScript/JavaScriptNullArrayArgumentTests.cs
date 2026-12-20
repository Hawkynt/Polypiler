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
/// <c>null</c> passed where JSDoc states an array reaches the parameter (#2396): JSDoc's array types admit
/// <c>null</c> unless they say <c>!</c>, and <c>panama.js</c> passes <c>null</c> for "no output needed", so
/// that <c>if (output)</c> is a test of <c>null</c> rather than folded to true. The expected values are
/// node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptNullArrayArgumentTests {

  private const string Source = """
    class P {
      /** @param {uint32[]} input @param {uint8[]} output @returns {void} */
      it(input, output) { if (output) { output.push(input ? input.length : 9); } }
      /** @param {uint8[]} output @returns {number} */
      only(output) { return output ? 1 : 0; }
      /** @param {uint8[]} output @returns {number} */
      never(output) { return output ? output.length : -1; }
    }
    export function nullFirst(n) { const p = new P(); const out = []; p.it(null, null); p.it(n > 0 ? [1, 2] : null, out); p.it(null, out); return out.length * 100 + out[0] * 10 + out[1]; }
    export function listFirst(n) { const p = new P(); const out = []; p.it([3], out); p.it(null, null); return out[0] + n; }
    export function onlyNull(n) { return new P().only(null) + n; }
    export function neverNull(n) { const p = new P(); return p.never([1, 2, 3]) + n; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("nulls.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: null passed before a list and after one, a literal null
  /// and a choice of an array and null; a parameter only null reaches, and one null never reaches.
  /// </summary>
  [TestCase("nullFirst", 0.0, 299.0)]
  [TestCase("nullFirst", 1.0, 229.0)]
  [TestCase("listFirst", 0.0, 1.0)]
  [TestCase("onlyNull", 0.0, 0.0)]
  [TestCase("neverNull", 0.0, 3.0)]
  public void NullWhereJsDocStatesAnArray_IsTested(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

}
