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
/// JSDoc's <c>boolean[]</c> states an Array of truth values (#2655), as <c>ShrinkInstance._partialClear(prefix, isUsed)</c> of
/// <c>compression/shrink.js</c> and <c>MoveToFront.encode(data, inUse)</c> of <c>compression/bzip2.js</c>: no typed array holds
/// booleans, so it is a plain Array. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBooleanArrayDocTests {

  private const string Source = """
    /** @param {int32[]} prefix @param {boolean[]} isUsed @returns {number} */
    function clear(prefix, isUsed) { let n = 0; for (let i = 0; i < isUsed.length; i++) if (isUsed[i] && prefix[i] > 0) { isUsed[i] = false; n++; } return n; }
    /** @param {number} k @returns {number} */
    export function f(k) {
      const used = new Array(4).fill(true);
      used[k & 3] = false;
      const p = [1, 0, 2, 3];
      const n = clear(p, used);
      let s = n;
      for (let i = 0; i < 4; i++) s = s * 2 + (used[i] ? 1 : 0);
      return s;
    }
    /** @param {boolean[]} flags @returns {number} */
    export function count(flags) { let c = 0; for (const b of flags) if (b) c++; return c; }
    /** @param {number} k @returns {number} */
    export function g(k) { /** @type {Array<boolean>[]} */ const rows = [[true, false], [k > 2, true]]; return count(rows[0]) * 10 + count(rows[1]); }
    """;

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("flags.mjs", Source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(string function, double argument) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, function, [argument]));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path and boundaries: a helper that reads and clears flags, the flag cleared first at either end.</summary>
  [TestCase(0.0, 36.0)]
  [TestCase(1.0, 48.0)]
  [TestCase(3.0, 36.0)]
  public void AHelperOfFlags_ReadsAndClearsThem(double k, double node)
    => Assert.That(Run("f", k), Is.EqualTo(node));

  /// <summary>Equivalence class and boundary: an exported parameter of flags takes an array of bool, an empty one as well.</summary>
  [Test]
  public void AnExportedParameterOfFlags_TakesAnArrayOfBool() {
    var module = Imported();
    Assert.That(module.Functions.Single(function => function.Name == "count").Parameters[0].Type, Is.EqualTo(IrType.Array(IrType.Bool)));
    var count = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false).Method("count");
    Assert.That(count.Invoke(null, [new[] { true, false, true }]), Is.EqualTo(2.0));
    Assert.That(count.Invoke(null, [System.Array.Empty<bool>()]), Is.EqualTo(0.0));
  }

  /// <summary>Equivalence class: rows of flags, spelled Array&lt;boolean&gt;[].</summary>
  [TestCase(0.0, 11.0)]
  [TestCase(5.0, 12.0)]
  public void RowsOfFlags_HoldArraysOfFlags(double k, double node)
    => Assert.That(Run("g", k), Is.EqualTo(node));

  /// <summary>Error path: an element no type spells stays refused for its JSDoc type.</summary>
  [Test]
  public void AnUnknownElement_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("flags.mjs", "/** @param {flag[]} f @returns {number} */\nexport function h(f) { return f.length; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member("PLY1101"));
}
