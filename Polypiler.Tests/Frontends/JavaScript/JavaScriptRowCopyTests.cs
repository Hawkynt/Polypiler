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
/// A fresh copy of rows that are arrays, made by <c>slice</c> or <c>concat</c>, that initialises a variable of rows that are lists
/// because a list is added to it (#2810): the variable takes a new list of copies of the rows where nobody writes the rows of the
/// copy or of what it copies - special/aes-siv.js's <c>const s2vInput = aadArray.slice(); s2vInput.push(plaintext);</c>. A row
/// written through either, or handed to a method that writes it, stays refused: the copy would hide the write. The expected
/// values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRowCopyTests {

  private const string Siv = """
    class Siv {
      constructor() {
        /** @type {uint8[][]} */
        this.aad = [];
        /** @type {uint8[]} */
        this.buffer = [];
      }
      /** @param {number} n */
      setAad(n) {
        /** @type {uint8[][]} */
        const strings = [];
        for (let i = 0; i < n; i++) {
          /** @type {uint8[]} */
          const row = [i + 1, i + 2];
          strings.push(row);
        }
        this.aad = strings;
      }
      /** @param {ELEMENT[][]} strings @returns {number} */
      sum(strings) { let s = 0; for (const row of strings) { s = s * 10 + row.length; for (const b of row) s += b; } return s; }
      /** @param {uint8[]} data */
      zero(data) { data[0] = 0; }
      /** @param {uint8[]} plaintext @param {uint8[][]} aad @returns {number} */
      encrypt(plaintext, aad) {
        /** @type {ELEMENT[][]} */
        ENCRYPT
      }
    }
    /** @returns {number} */
    export function run() {
      const siv = new Siv();
      siv.setAad(COUNT);
      siv.buffer.push(7, 8, 9);
      return siv.encrypt(siv.buffer, siv.aad);
    }
    """;

  private const string Sliced = "const input = aad.slice(); input.push(plaintext); return this.sum(input);";

  private static string Source(string encrypt = Sliced, int count = 2, string element = "uint8")
    => Siv.Replace("ENCRYPT", encrypt).Replace("COUNT", count.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("ELEMENT", element);

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("siv.mjs", source);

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

  private static void AssertRefused(string source) {
    var imported = Import(source);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("[] list where").And.Some.Contains("list list is expected"), string.Join("; ", imported.Diagnostics));
  }

  /// <summary>Happy path and boundaries: no rows sliced, so the pushed row only (node gives 27); one row (77); three (5817).</summary>
  [TestCase(0, 27.0)]
  [TestCase(1, 77.0)]
  [TestCase(3, 5817.0)]
  public void ASliceOfArrayRowsThatAListJoins_IsAListOfCopies(int count, double node) => AssertRuns(Source(count: count), node);

  /// <summary>
  /// Equivalence classes: a concat in place of the slice (node gives 57597); rows of narrower numbers where wider ones are declared
  /// (597); a row stored into the copy and its length set, which change the copy and none of its rows (277).
  /// </summary>
  [TestCase("const input = aad.concat(aad); input.push(plaintext); return this.sum(input);", "uint8", 57597.0)]
  [TestCase(Sliced, "number", 597.0)]
  [TestCase("const input = aad.slice(); input.push(plaintext); input[0] = plaintext; input.length = 2; return this.sum(input);", "uint8", 277.0)]
  public void AConcatWiderRowsOrAStoreOfARow_AreCopiedToo(string encrypt, string element, double node) => AssertRuns(Source(encrypt, element: element), node);

  /// <summary>
  /// Error paths: a row written through the copy (node gives 1037: the original sees it), through the original after the copy (5497),
  /// or by a method the copy hands it to (497) stays refused; so does a copy of a field, whose other holders the function does not
  /// see, a concat of more than variables, and a copy a declaration does not take.
  /// </summary>
  [TestCase("const input = aad.slice(); input.push(plaintext); input[0][0] = 99; return this.sum(aad);")]
  [TestCase("const input = aad.slice(); input.push(plaintext); aad[0][0] = 50; return this.sum(input);")]
  [TestCase("const input = aad.slice(); input.push(plaintext); this.zero(input[0]); return this.sum(input);")]
  [TestCase("const input = this.aad.slice(); input.push(plaintext); return this.sum(input) + aad.length;")]
  [TestCase("const input = aad.concat(aad.slice()); input.push(plaintext); return this.sum(input);")]
  [TestCase("let input = [plaintext]; input = aad.slice(); input.push(plaintext); return this.sum(input);")]
  public void ARowSomebodyWrites_StaysRefused(string encrypt) => AssertRefused(Source(encrypt));

  /// <summary>
  /// Error paths: between the copy and its last use a row may be written under another name - a variable the literal that was copied
  /// holds (node gives 567), the field the parameter came from (5497), a method that writes that field (497), a variable of a row of
  /// the copy read after the write (50), a use in a loop whose body writes (6094), a function called later (5497) - so the copy
  /// would hide the write.
  /// </summary>
  [TestCase("/** @type {uint8[]} */ const row = [1, 2]; /** @type {uint8[][]} */ const rows = [row]; /** @type {uint8[][]} */ const input = rows.slice(); input.push(plaintext); row[0] = 50; return this.sum(input);")]
  [TestCase("const input = aad.slice(); input.push(plaintext); this.aad[0][0] = 50; return this.sum(input);")]
  [TestCase("const input = aad.slice(); input.push(plaintext); this.aad[0][0]++; return this.sum(input);")]
  [TestCase("const input = aad.slice(); input.push(plaintext); this.zero(this.aad[0]); return this.sum(input);")]
  [TestCase("const input = aad.slice(); input.push(plaintext); const first = input[0]; this.aad[0][0] = 50; return first[0];")]
  [TestCase("const input = aad.slice(); input.push(plaintext); let s = 0; for (let i = 0; i < 2; i++) { s += this.sum(input); this.aad[0][0] = 50; } return s;")]
  [TestCase("const input = aad.slice(); input.push(plaintext); const later = () => this.sum(input); this.aad[0][0] = 50; return later();")]
  public void ARowWrittenUnderAnotherNameWhileTheCopyIsUsed_IsRefused(string encrypt) => AssertRefused(Source(encrypt));

  /// <summary>
  /// Error paths: a method of the list that hands out its rows, or compares them by identity, tells a copy of a row from the row: a
  /// row written through a second slice (node gives 1037: the original sees it) or through <c>at</c>, and a row looked up (0).
  /// </summary>
  [TestCase("const input = aad.slice(); input.push(plaintext); const again = input.slice(); again[0][0] = 99; return this.sum(aad);")]
  [TestCase("const input = aad.slice(); input.push(plaintext); const again = aad.slice(); again[0][0] = 99; return this.sum(input);")]
  [TestCase("const input = aad.slice(); input.push(plaintext); return input.indexOf(plaintext);")]
  public void ACopyWhoseRowsAMethodHandsOutOrCompares_IsRefused(string encrypt) => AssertRefused(Source(encrypt));

  /// <summary>Boundary: a write behind the last use of the copy is seen by no one, so the copy stands (node gives 597 and 647).</summary>
  [TestCase("const input = aad.slice(); input.push(plaintext); const sum = this.sum(input); this.aad[0][0] = 50; return sum;", 597.0)]
  [TestCase("const input = aad.slice(); input.push(plaintext); const sum = this.sum(input); this.aad[0][0] = 50; return sum + this.aad[0][0];", 647.0)]
  public void ARowWrittenBehindTheLastUseOfTheCopy_IsNoWriteToIt(string encrypt, double node) => AssertRuns(Source(encrypt), node);

}
