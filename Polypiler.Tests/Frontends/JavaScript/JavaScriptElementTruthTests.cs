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
/// The truth of an element read past the end of an Array (#2803): JavaScript reads <c>undefined</c> there, which is false, so
/// <c>if (grid[row][col])</c> skips the cells a short row lacks, as <c>classical/bazeries.js</c> does. Inside, the element counts
/// as it always does. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptElementTruthTests {

  private const string Source = """
    /** @param {int32} width @returns {string} */
    export function columns(width) {
      /** @type {string[][]} */
      const grid = [];
      for (let r = 0; r < 2; r++) {
        /** @type {string[]} */
        const cells = [];
        grid.push(cells);
      }
      const text = "abcde";
      let pos = 0;
      for (let r = 0; r < 2; r++)
        for (let c = 0; c < width && pos < text.length; c++)
          grid[r][c] = text.charAt(pos++);
      let out = '';
      for (let c = 0; c < width; c++)
        for (let r = 0; r < 2; r++)
          if (grid[r][c]) out += grid[r][c];
      return out;
    }
    /** @param {int32} i @returns {string} */
    export function numbers(i) {
      /** @type {number[]} */
      const values = [];
      values.push(0);
      values.push(5);
      values.push(NaN);
      return values[i] ? "yes" : "no";
    }
    /** @param {number} i @returns {string} */
    export function fraction(i) {
      /** @type {number[]} */
      const values = [];
      values.push(7);
      values.push(8);
      return !values[i] ? "no" : "yes";
    }
    /** @param {int32} i @returns {string} */
    export function flags(i) {
      /** @type {boolean[]} */
      const values = [];
      values.push(true);
      values.push(false);
      return values[i] && i >= 0 ? "set" : "clear";
    }
    /** @param {int32} i @returns {string} */
    export function boxes(i) {
      /** @type {{ v: number }[]} */
      const values = [];
      values.push({ v: 1 });
      return values[i] || i > 5 ? "box" : "none";
    }
    /** @param {Uint8Array} b @param {int32} i @returns {string} */
    export function typed(b, i) { return b[i] ? "on" : "off"; }
    /** @param {Uint8Array} b @returns {int32} */
    export function counted(b) {
      let n = 0;
      for (let i = 0; i < b.length; i++) if (b[i]) n++;
      return n;
    }
    class Batches {
      constructor() {
        /** @type {uint8[][]} */
        this.encoded = [];
      }
      /** @param {int32} i @returns {int32} */
      count(i) {
        /** @type {uint8[]} */
        const row = [];
        row.push(1);
        row.push(2);
        this.encoded.push(row);
        return this.encoded[i] ? this.encoded[i].length : 0;
      }
    }
    /** @param {int32} i @returns {int32} */
    export function rows(i) { return new Batches().count(i); }
    /** @param {int32} i @returns {string} */
    export function value(i) {
      /** @type {string[]} */
      const values = [];
      values.push("x");
      return values[i] + "!";
    }
    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  /// <summary>What the interpreter and the C# translation compute for a call; both are compared with node's outcome.</summary>
  private static void AssertOutcome(string function, object[] arguments, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall(function, arguments)), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method(function), new PrototypeCall(function, arguments)), Is.EqualTo(expected), "C#");
  }

  /// <summary>The scenario: a grid with a short last row read by columns skips the missing cells; a width that fills every row reads them all.</summary>
  [TestCase(3, "adbec")]
  [TestCase(4, "aebcd")]
  [TestCase(5, "abcde")]
  [TestCase(1, "ab")]
  public void AShortRow_ReadByColumns_SkipsTheMissingCells(int width, string expected) => AssertOutcome("columns", [width], expected);

  /// <summary>Boundaries and the classes of numbers: 0 and NaN are false inside, everything outside is false.</summary>
  [TestCase(-1, "no")]
  [TestCase(0, "no")]
  [TestCase(1, "yes")]
  [TestCase(2, "no")]
  [TestCase(3, "no")]
  [TestCase(4, "no")]
  public void ANumber_CountsAsTrueOnlyInsideAndNonZero(int index, string expected) => AssertOutcome("numbers", [index], expected);

  /// <summary>An index that is a double names an element only at an integer: a fraction, a NaN and -0 as JavaScript reads them.</summary>
  [TestCase(0d, "yes")]
  [TestCase(-0d, "yes")]
  [TestCase(1d, "yes")]
  [TestCase(0.5d, "no")]
  [TestCase(double.NaN, "no")]
  [TestCase(2d, "no")]
  [TestCase(-1d, "no")]
  public void AFractionalIndex_ReadsUndefined(double index, string expected) => AssertOutcome("fraction", [index], expected);

  /// <summary>Booleans inside &amp;&amp;, references inside ||: the read past the end is false, the other operand decides.</summary>
  [TestCase("flags", 0, "set")]
  [TestCase("flags", 1, "clear")]
  [TestCase("flags", 2, "clear")]
  [TestCase("boxes", 0, "box")]
  [TestCase("boxes", 1, "none")]
  [TestCase("boxes", 6, "box")]
  public void BooleansAndReferences_OutsideAreFalse(string function, int index, string expected) => AssertOutcome(function, [index], expected);

  /// <summary>A row of a list of rows is a list nothing absent reaches: true inside, false outside, as batched-sparse-code counts its batches.</summary>
  [TestCase(0, "2")]
  [TestCase(1, "0")]
  [TestCase(-1, "0")]
  public void ARowOfAListOfRows_IsTrueOnlyInside(int index, string expected) => AssertOutcome("rows", [index], expected);

  /// <summary>A typed array reads undefined past its length as well.</summary>
  [TestCase(0, "on")]
  [TestCase(1, "off")]
  [TestCase(2, "off")]
  [TestCase(-1, "off")]
  public void ATypedArray_OutsideIsFalse(int index, string expected) => AssertOutcome("typed", [new byte[] { 1, 0 }, index], expected + " | [1,0]");

  /// <summary>Error path: the element used as a value past the end still traps, as caveat js-oob-read says.</summary>
  [Test]
  public void AReadUsedAsAValue_StillTraps() {
    AssertOutcome("value", [0], "x!");
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall("value", [1])), Does.StartWith("trap"));
  }

  /// <summary>A read the loop proves inside the array keeps its plain test: no length is compared in the condition.</summary>
  [Test]
  public void AReadProvenInside_IsAPlainTest() {
    AssertOutcome("counted", [new byte[] { 1, 0, 3 }], "2 | [1,0,3]");
    var counted = Module.Functions.Single(function => function.Name == "counted");
    // The length of the loop's bound alone: the condition compares none.
    Assert.That(IrTree.Nodes(counted.Body).OfType<IrArrayLength>().Count(), Is.EqualTo(1));
  }
}
