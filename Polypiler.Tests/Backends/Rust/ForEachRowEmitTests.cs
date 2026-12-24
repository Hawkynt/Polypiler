using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A row a loop over a list writes (#2863): the loop's variable is a copy of the row, bound <c>mut</c> where nothing sees that
/// the list keeps the original - a list of the function's own that nothing reads after the loop (modes/xts.js clearing its
/// tweaks) - and refused where something may.
/// </summary>
[TestFixture]
public sealed class ForEachRowEmitTests {

  private const string Refusal = "'a row a loop over its list writes, which the list keeps'";

  private static string Source(string after) => """
    /** @param {uint8[]} a @returns {void} */
    function clear(a) { for (let i = 0; i < a.length; ++i) a[i] = 0; }
    /** @param {int32} n @returns {int32} */
    export function f(n) {
      /** @type {uint8[][]} */
      const rows = [];
      for (let i = 0; i < 2; ++i) rows.push(new Uint8Array([n & 255, i]));
      let s = rows[0][0] + rows[1][1];
      for (const row of rows) clear(row);
      AFTER
      return s;
    }
    """.Replace("AFTER", after, System.StringComparison.Ordinal);

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("rows.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("rows.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void ARowWrittenWhereTheListIsNotReadAfter_IsMutable() {
    var text = Emitted(Source(""));
    Assert.That(text, Does.Contain("let mut row = entry.clone();"));
    Assert.That(Problems(Source("")), Has.None.Contain(Refusal));
  }

  [TestCase("s += rows[0][0];", TestName = "ARowWrittenWhereTheListIsReadAfter_IsRefused")]
  [TestCase("s += rows.length;", TestName = "ARowWrittenWhereTheListsLengthIsReadAfter_IsRefused")]
  public void ARowWrittenWhereTheListIsReadAfter(string after)
    => Assert.That(Problems(Source(after)), Has.Some.Contain(Refusal));

  [Test]
  public void ARowWrittenOfAParametersList_IsRefused()
    => Assert.That(Problems("""
      /** @param {uint8[]} a @returns {void} */
      function clear(a) { for (let i = 0; i < a.length; ++i) a[i] = 0; }
      /** @param {uint8[][]} rows @returns {void} */
      function wipe(rows) { for (const row of rows) clear(row); }
      /** @param {int32} n @returns {int32} */
      export function f(n) {
        /** @type {uint8[][]} */
        const rows = [];
        rows.push(new Uint8Array([n & 255]));
        wipe(rows);
        return rows[0][0];
      }
      """), Has.Some.Contain(Refusal));

  [Test]
  public void ARowWrittenInALoopThatComesRoundAgain_IsRefused()
    => Assert.That(Problems("""
      /** @param {uint8[]} a @returns {void} */
      function clear(a) { for (let i = 0; i < a.length; ++i) a[i] = 0; }
      /** @param {int32} n @returns {int32} */
      export function f(n) {
        /** @type {uint8[][]} */
        const rows = [];
        rows.push(new Uint8Array([n & 255]));
        let s = 0;
        for (let k = 0; k < 2; ++k) {
          s += rows[0][0];
          for (const row of rows) clear(row);
        }
        return s;
      }
      """), Has.Some.Contain(Refusal));

  /// <summary>Two loops whose variables share the name: the one that only reads stays as it is, though the list is read after it.</summary>
  [Test]
  public void AReadingLoopBeforeAWritingOne_IsNotRefused() {
    var source = Source("").Replace("for (const row of rows) clear(row);", "for (const row of rows) s += row[0];\n  for (const row of rows) clear(row);", System.StringComparison.Ordinal);
    var text = Emitted(source);
    Assert.That(text, Does.Contain("let row = entry.clone();"));
    Assert.That(text, Does.Contain("let mut row = entry1.clone();"));
  }

  [Test]
  public void ARowOnlyRead_StaysImmutable() {
    var source = Source("").Replace("clear(row);", "s += row[0];", System.StringComparison.Ordinal);
    Assert.That(Emitted(source), Does.Contain("let row = entry.clone();"));
    Assert.That(Problems(source), Has.None.Contain(Refusal));
  }

}
