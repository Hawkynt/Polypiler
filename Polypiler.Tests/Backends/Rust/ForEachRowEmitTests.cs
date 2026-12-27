using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A row a loop over a list writes (#2863, #2785): a loop that writes it through the variable walks the list by index, so the
/// write reaches the list (modes/xts.js clearing its tweaks); a copy that a write misses is refused where something may see it.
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

  /// <summary>
  /// A loop that writes its row through a call walks the list by index (#2785), whether the list is read after it or not,
  /// is a parameter or comes round again: the write reaches the list's own row, and nothing is refused.
  /// </summary>
  [TestCase("", TestName = "ARowWrittenWhereTheListIsNotReadAfter_WalksTheList")]
  [TestCase("s += rows[0][0];", TestName = "ARowWrittenWhereTheListIsReadAfter_WalksTheList")]
  [TestCase("s += rows.length;", TestName = "ARowWrittenWhereTheListsLengthIsReadAfter_WalksTheList")]
  public void ARowWrittenThroughACall_WalksTheList(string after) {
    Assert.That(Emitted(Source(after)), Does.Contain("&mut rows[at]"));
    Assert.That(Problems(Source(after)), Has.None.Contain(Refusal));
  }

  [Test]
  public void ARowWrittenOfAParametersList_WalksTheList()
    => Assert.That(Emitted("""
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
      """), Does.Contain("&mut rows[at]"));

  /// <summary>
  /// A row written and then given another array cannot be walked by index; its copy is refused where the list is read after
  /// (#2863), while one given another array before anything else stays a copy of its own (#2785).
  /// </summary>
  [TestCase("clear(row); row = new Uint8Array([1]);", true)]
  [TestCase("row = new Uint8Array([1]); clear(row);", false)]
  public void ARowGivenAnotherArray_IsRefusedOnlyWhereItWasWrittenFirst(string body, bool refused) {
    var source = Source("s += rows[0][0];").Replace("for (const row of rows) clear(row);", "for (let row of rows) { " + body + " }", System.StringComparison.Ordinal);
    Assert.That(Problems(source).Any(problem => problem.Contains(Refusal, System.StringComparison.Ordinal)), Is.EqualTo(refused));
  }

  /// <summary>Two loops whose variables share the name: the one that only reads stays as it is, the writing one walks the list.</summary>
  [Test]
  public void AReadingLoopBeforeAWritingOne_IsNotRefused() {
    var source = Source("").Replace("for (const row of rows) clear(row);", "for (const row of rows) s += row[0];\n  for (const row of rows) clear(row);", System.StringComparison.Ordinal);
    var text = Emitted(source);
    Assert.That(text, Does.Contain("let row = entry.clone();"));
    Assert.That(text, Does.Contain("&mut rows[at]"));
  }

  [Test]
  public void ARowOnlyRead_StaysImmutable() {
    var source = Source("").Replace("clear(row);", "s += row[0];", System.StringComparison.Ordinal);
    Assert.That(Emitted(source), Does.Contain("let row = entry.clone();"));
    Assert.That(Problems(source), Has.None.Contain(Refusal));
  }

}
