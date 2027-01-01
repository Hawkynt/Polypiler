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
/// Rows that are arrays passed where a parameter the function only reads takes rows that are lists, and lists where it takes
/// arrays (#2759): the parameter takes a new list or array of copies of the rows, their numbers widened where it takes wider ones,
/// and null kept null - modes/siv.js's <c>this._s2v([...this.aad, this.inputBuffer])</c>, classical/foursquare.js's
/// <c>this.findPosition(this.square1, char1)</c>. A function that writes a row, itself or through a function it hands it to,
/// stays refused: the copy would hide the write. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRenestedRowsTests {

  private const string Vectors = """
    export class S {
      constructor() {
        /** @type {uint8[][]} */
        this.aad = [];
        /** @type {BUFFER[]} */
        this.buffer = [];
      }
      /** @param {BUFFER[]} data */
      feed(data) { for (const b of data) this.buffer.push(b); }
      /** @param {uint8[][]} vectors */
      set(vectors) { this.aad = vectors; }
      /**
       * @param {uint8[][]} strings
       * @returns {number}
       */
      sum(strings) {
        BODY
      }
      /** @param {uint8[]} data @returns {number} */
      len(data) { return data.slice(0).length; }
      /** @param {uint8[]} data */
      zero(data) { data[0] = 0; }
      /** @returns {number} */
      run() { return RUN; }
    }
    /** @returns {number} */ export function run() { const s = new S(); SET s.feed(FED); return s.run(); }
    """;

  private const string Weighed = """
    let s = 0;
    for (let i = 0; i < strings.length; i++) {
      if (strings[i] === null) continue;
      for (let j = 0; j < strings[i].length; j++) s += strings[i][j] * (i + 1);
    }
    return s;
    """;

  private const string Squares = """
    export class Q {
      constructor() {
        /** @type {string[][]} */
        this.a = this.make("ABCD");
        /** @type {string[][]} */
        this.b = this.make("WXYZ");
      }
      /**
       * @param {string} t
       * @returns {string[][]}
       */
      make(t) {
        /** @type {string[][]} */
        const square = [];
        for (let r = 0; r < 2; r++) {
          /** @type {string[]} */
          const cells = [];
          for (let c = 0; c < 2; c++) cells.push(t[r * 2 + c]);
          square.push(cells);
        }
        return square;
      }
      /**
       * @param {string[][]} square
       * @param {string} ch
       * @returns {number}
       */
      find(square, ch) {
        SEARCH
        return -1;
      }
    }
    /** @returns {number} */ export function run() { const q = new Q(); return q.find(q.a, "C") * 10 + q.find(q.b, "Z"); }
    """;

  private static string Vector(string body = Weighed, string run = "this.sum([...this.aad, this.buffer])", string set = "s.set([[1, 2], [3]]);", string buffer = "uint8", string fed = "[4, 5, 6]")
    => Vectors.Replace("BODY", body).Replace("RUN", run).Replace("SET", set).Replace("BUFFER", buffer).Replace("FED", fed);

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("rows.mjs", source);

  private static void AssertRuns(string source, double node) {
    var imported = Import(source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(node));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("$renest").Or.Contain("_renest"), text);
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [])), Is.EqualTo(node));
  }

  private static void AssertRefused(string source, string message) {
    var imported = Import(source);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", imported.Diagnostics));
  }

  /// <summary>Happy path: arrays spread with a list behind them into a literal the parameter only reads (node gives 54).</summary>
  [Test]
  public void ArraysSpreadBesideAList_AreCopiedIntoLists() => AssertRuns(Vector(), 54);

  /// <summary>Equivalence class: rows of strings built by pushes, searched, and tested for being missing (node gives 23 for both).</summary>
  [TestCase("for (let r = 0; r < 2; r++) for (let c = 0; c < 2; c++) if (square[r][c] === ch) return r * 2 + c;")]
  [TestCase("for (let r = 0; r < 2; r++) { if (!square[r]) return -2; for (let c = 0; c < 2; c++) if (square[r][c] === ch) return r * 2 + c; }")]
  public void RowsOfStringsPushed_AreCopiedIntoArrays(string search) => AssertRuns(Squares.Replace("SEARCH", search), 23);

  /// <summary>Equivalence classes: rows handed to a method that only slices them (node gives 6), rows of narrower numbers beside a list of doubles (node gives 55.5).</summary>
  [TestCase("let s = 0; for (let i = 0; i < strings.length; i++) s += this.len(strings[i]); return s;", "uint8", "[4, 5, 6]", 6.0)]
  [TestCase(Weighed, "number", "[4.5, 5, 6]", 55.5)]
  [TestCase("let s = 0; for (const row of strings) s += row.length; return s;", "uint8", "[4, 5, 6]", 6.0)]
  public void RowsReadElsewhereOrWidened_AreCopied(string body, string buffer, string fed, double node) => AssertRuns(Vector(body, buffer: buffer, fed: fed), node);

  /// <summary>Boundaries: an empty spread leaves the list alone (node gives 15); a row of the spread that is null stays a row, null (node gives 3).</summary>
  [TestCase("s.set([]);", Weighed, 15.0)]
  [TestCase("s.set([[1, 2], null]);", "return strings.length;", 3.0)]
  public void AnEmptySpreadOrANullRow_IsKept(string set, string body, double node) => AssertRuns(Vector(body, set: set), node);

  /// <summary>Error paths: a function that writes a row, itself or through a method it hands the row to, is refused as before.</summary>
  [Test]
  public void ARowWritten_StaysRefused() {
    AssertRefused(Squares.Replace("SEARCH", "for (let r = 0; r < 2; r++) for (let c = 0; c < 2; c++) if (square[r][c] === ch) { square[r][c] = \"?\"; return r * 2 + c; }"),
      "string list list where string[] list is expected");
    foreach (var body in new[] {
      "for (let i = 0; i < strings.length; i++) this.zero(strings[i]); return strings.length;",
      "strings[0][0]++; return strings.length;",
      "for (const row of strings) row[0] = 1; return strings.length;"
    })
      AssertRefused(Vector(body), "a spread of a list of uint8[] in a literal");
  }

}
