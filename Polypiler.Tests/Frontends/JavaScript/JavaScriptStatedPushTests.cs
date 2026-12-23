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
/// push onto an Array JSDoc states as <c>T[]</c> (#2805): a typed array has no push, so a stated array that grows is an Array, a
/// list of the IR, whatever it is made of - a literal, a slice of a row, an element of a list of rows. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedPushTests {

  private const string Source = """
    /** @param {uint8[][]} A @param {uint8[]} b @returns {string} */
    export function augment(A, b) {
      let out = '';
      for (let i = 0; i < A.length; i++) {
        /** @type {uint8[]} */
        const row = A[i].slice();
        row.push(b[i]);
        out += row.length + ":" + row[row.length - 1] + " ";
      }
      return out;
    }
    /** @returns {string} */
    export function demo() { return augment([[1, 2], [3]], [9, 8]); }
    /** @param {int32} n @returns {string} */
    export function pad(n) {
      /** @type {uint8[]} */
      let received = [1, 0, 1];
      for (let z = 0; z < n; ++z) received.push(0);
      return received.length + "/" + received[received.length - 1];
    }
    /** @param {int32} v @returns {number} */
    export function wide(v) {
      /** @type {uint8[]} */
      const row = [];
      row.push(v);
      return row[0];
    }
    /** @param {int32} n @returns {int32} */
    export function rows(n) {
      /** @type {int32[][]} */
      const grid = [[1], [2, 3]];
      for (let i = 0; i < n; i++) grid[i % 2].push(i);
      return grid[0].length * 10 + grid[1].length;
    }
    /** @param {uint8[]} d @returns {int32} */
    function grow(d) { d.push(1); return d.length; }
    /** @returns {int32} */
    export function grown() { return grow([5, 6]); }
    /** @returns {number} */
    export function popped() {
      /** @type {int32[]} */
      const stack = [4, 5, 6];
      stack.pop();
      stack.unshift(9);
      return stack[0] * 100 + stack.length;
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

  /// <summary>The scenario: a row copied with slice and given one more element, as expander-code augments its matrix.</summary>
  [Test]
  public void ARowCopiedWithSlice_GrowsByPush()
    => AssertOutcome("demo", [], "3:9 2:8 ");

  /// <summary>Boundaries of the padding: none, two; a received word padded with zeros, as hamming pads a shortened code.</summary>
  [TestCase(0, "3/1")]
  [TestCase(2, "5/0")]
  public void AStatedLiteral_IsPaddedByPush(int count, string expected) => AssertOutcome("pad", [count], expected);

  /// <summary>An Array stores a number as it is: a value outside uint8 is kept, not wrapped, onto an empty row.</summary>
  [TestCase(300, "300")]
  [TestCase(-1, "-1")]
  [TestCase(255, "255")]
  public void APushedNumber_IsKeptAsItIs(int value, string expected) => AssertOutcome("wide", [value], expected);

  /// <summary>Equivalence classes: the rows of a stated int32[][] grow; pop and unshift change a stated int32[].</summary>
  [TestCase("rows", 0, "12")]
  [TestCase("rows", 3, "33")]
  public void RowsOfAStatedGrid_Grow(string function, int count, string expected) => AssertOutcome(function, [count], expected);

  /// <summary>A stated parameter that grows takes a list, which the literal its caller passes becomes.</summary>
  [Test]
  public void AStatedParameterThatGrows_TakesAList() => AssertOutcome("grown", [], "3");

  [Test]
  public void PopAndUnshift_ChangeAStatedArray() => AssertOutcome("popped", [], "903");

  /// <summary>Error path: a typed array made with new Uint8Array has no push, in JavaScript as here.</summary>
  [Test]
  public void PushOntoATypedArray_IsRefused() {
    var imported = JavaScriptFrontend.Import("m.mjs", "/** @returns {int32} */\nexport function f() {\n  /** @type {uint8[]} */\n  const t = new Uint8Array(2);\n  t.push(1);\n  return t.length;\n}");
    Assert.That(imported.Diagnostics, Has.Some.Matches<Diagnostic>(diagnostic => diagnostic.Message.Contains("t.push")));
  }
}
