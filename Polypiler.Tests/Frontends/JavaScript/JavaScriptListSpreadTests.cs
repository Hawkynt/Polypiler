using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Spreads that build or change a list (#2808): <c>[...rows, row]</c> of a list of arrays, as <c>block/shark.js</c> copies its key
/// rows, and <c>splice(start, count, ...items)</c>, as <c>aead/forkae.js</c> lays a key into its tweakey. The expected values are
/// node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptListSpreadTests {

  private const string Source = """
    /** @param {int32} n @returns {string} */
    export function rows(n) {
      /** @type {uint32[][]} */
      const head = [];
      for (let i = 0; i < n; i++) head.push([i, i * 2]);
      /** @type {uint32[][]} */
      const tail = [];
      tail.push([7, 8.5 - 0.5]);
      const all = [...head, [5, 6], ...tail];
      const alone = [...head];
      alone.push([9]);
      let s = all.length + ":" + alone.length + ":" + head.length;
      for (let i = 0; i < all.length; i++) s += "|" + all[i][0] + "," + all[i][1];
      return s + (n > 0 ? "=" + (all[0] === head[0]) : "");
    }
    /** @param {int32} start @param {int32} count @returns {string} */
    export function spliced(start, count) {
      /** @type {uint8[]} */
      const a = [1, 2, 3, 4, 5];
      /** @type {uint8[]} */
      const b = [8, 9];
      a.splice(start, count, ...b);
      a.splice(1, 1, 6, 7);
      return a.join(",");
    }
    /** @returns {string} */
    export function self() {
      /** @type {uint8[]} */
      const a = [1, 2];
      a.splice(1, 0, ...a);
      return a.join(",");
    }

    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static void AssertOutcome(string function, object[] arguments, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall(function, arguments)), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method(function), new PrototypeCall(function, arguments)), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Happy path and boundaries: spreads at each end around an element, a spread alone, empty spreads; the rows are the very
  /// arrays spread, and the copy is a list of its own.
  /// </summary>
  [TestCase(0, "2:1:0|5,6|7,8")]
  [TestCase(2, "4:3:2|0,0|1,2|5,6|7,8=true")]
  public void ASpreadOfRows_BuildsAListOfThem(int n, string expected) => AssertOutcome("rows", [n], expected);

  /// <summary>
  /// Equivalence classes and boundaries of splice with items: a start at 0, inside, negative, before the first and past the end; a
  /// count of none, some, more than there are and a negative one; items spread and items listed.
  /// </summary>
  [TestCase(0, 0, "8,6,7,1,2,3,4,5")]
  [TestCase(0, 2, "8,6,7,3,4,5")]
  [TestCase(3, 5, "1,6,7,3,8,9")]
  [TestCase(-2, 1, "1,6,7,3,8,9,5")]
  [TestCase(-9, 1, "8,6,7,2,3,4,5")]
  [TestCase(9, 1, "1,6,7,3,4,5,8,9")]
  [TestCase(2, -1, "1,6,7,8,9,3,4,5")]
  public void SpliceWithItems_PutsThemWhereItRemoves(int start, int count, string expected) => AssertOutcome("spliced", [start, count], expected);

  /// <summary>Boundary: a spread of the list itself sees its elements from before the change.</summary>
  [Test]
  public void ASpreadOfTheListItself_SeesItBeforeTheChange() => AssertOutcome("self", [], "1,1,2,2");

  /// <summary>Error path: a spread of a string into a list of arrays stays refused.</summary>
  [Test]
  public void ASpreadOfAString_IsRefused() {
    var imported = JavaScriptFrontend.Import("m.mjs", "/** @param {string} t @returns {int32} */\nexport function f(t) {\n  const rows = [[1], ...t];\n  return rows.length;\n}");
    Assert.That(imported.Diagnostics, Has.Some.Matches<Diagnostic>(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
  }
}
