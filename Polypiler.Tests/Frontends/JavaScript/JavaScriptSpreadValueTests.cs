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
/// <c>splice</c> with spread values (forkae.js) and a spread in a literal of a list of arrays or objects (shark.js), #2737. The
/// expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSpreadValueTests {

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("spread.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string Values(object? value) => Convert.ToDouble(value).ToString(System.Globalization.CultureInfo.InvariantCulture);

  private static void Agrees(string source, string function, string node) {
    var module = Imported(source);
    Assert.That(Values(IrInterpreter.Call(module, function, [])), Is.EqualTo(node), "interpreter");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Values(compiled.Method(function).Invoke(null, [])), Is.EqualTo(node), "C#");
  }

  private const string Splices = """
    /** @param {number[]} a @returns {number} */
    function digest(a) { let s = a.length * 1000000; for (let i = 0; i < a.length; i++) s += a[i] * (i + 1) * (i + 1); return s; }
    /** @param {number[]} data @param {number} size @returns {number[]} */
    function pad(data, size) {
      /** @type {number[]} */
      const padded = new Array(size).fill(0);
      padded.splice(0, data.length, ...data);
      if (data.length < size) padded[data.length] = 0x80;
      return padded;
    }
    /** @returns {number} */ export function padded() { return digest(pad([1, 2, 3], 6)); }
    /** @returns {number} */ export function fromEnd() { /** @type {number[]} */ const a = [1, 2, 3, 4, 5]; a.splice(-2, 1, ...[9, 8], 7); return digest(a); }
    /** @returns {number} */ export function past() { /** @type {number[]} */ const a = [1, 2, 3]; a.splice(1, 99, ...a.slice(0, 1)); return digest(a); }
    /** @returns {number} */ export function beyond() { /** @type {number[]} */ const a = [1, 2]; a.splice(7, -1, ...[5, 6]); return digest(a); }
    /** @returns {number} */ export function empty() { /** @type {number[]} */ const a = [1, 2, 3]; a.splice(-9, 2, ...[]); return digest(a); }
    """;

  /// <summary>
  /// Happy path and boundaries of splice with spread values: a count equal to the values, a start from the end and values after
  /// the spread, a count past the end with the list's own elements spread, a start past the end and a negative count, a start
  /// before the beginning and nothing spread; each list as its length and its elements weighed by their places.
  /// </summary>
  [TestCase("padded", "6002084")]
  [TestCase("fromEnd", "7000877")]
  [TestCase("past", "2000005")]
  [TestCase("beyond", "4000150")]
  [TestCase("empty", "1000003")]
  public void SpliceWithSpreadValues_RemovesAndInserts(string function, string node) => Agrees(Splices, function, node);

  /// <summary>Error path: a spread as the start of splice stays refused.</summary>
  [Test]
  public void ASpreadStart_IsRefused() {
    var imported = JavaScriptFrontend.Import("spread.mjs", "/** @returns {number[]} */ export function f() { /** @type {number[]} */ const a = [1, 2, 3]; a.splice(...[0, 1], ...[4]); return a; }\n");
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("a spread argument", StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }

  private const string Lists = """
    /** @returns {number} */ export function rows() {
      /** @type {Uint32Array[]} */ const head = [new Uint32Array([1, 2]), new Uint32Array([3])];
      const all = [...head, new Uint32Array([4, 5, 6]), ...head];
      let s = 0;
      for (const row of all) s = s * 10 + row.length;
      return s;
    }
    /** @returns {number} */ export function none() { /** @type {Uint32Array[]} */ const head = []; const all = [...head]; return all.length; }
    """;

  /// <summary>Happy path and boundary of a spread in a literal of a list of arrays: values between two spreads (node gives 21321), an empty spread (0).</summary>
  [TestCase("rows", "21321")]
  [TestCase("none", "0")]
  public void ASpreadInAListOfArrays_AddsTheElementsInOrder(string function, string node) => Agrees(Lists, function, node);
}
