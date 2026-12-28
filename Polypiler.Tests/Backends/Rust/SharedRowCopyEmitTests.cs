using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A copy into a whole row of a list of arrays that is shared, as a field keeps lists of its type (block/darkcrypt-khufu512.js,
/// <c>table.set(rawSeed)</c> of a row of <c>octets</c>): the source is bound first, then the position, and the list is borrowed
/// exclusive for the copy alone. A source that names the list, or calls what might, keeps it refused.
/// </summary>
[TestFixture]
public sealed class SharedRowCopyEmitTests {

  private const string Source = """
    class Keeper {
      /** @param {uint32[][]} t */
      constructor(t) {
        /** @type {uint32[][]} */
        this.t = t;
      }
      /** @returns {uint32} */
      sum() {
        let s = 0;
        for (let i = 0; i < this.t.length; i++) s = (s * 31 + this.t[i][0] + this.t[i][1] * 7 + this.t[i][2]) >>> 0;
        return s;
      }
    }
    /** @param {int32} k @returns {uint32[][]} */
    function build(k) {
      /** @type {uint32[][]} */
      const rows = [new Uint32Array(3), new Uint32Array(3)];
      const src = new Uint32Array([k, k * 2, k * 3]);
      for (let r = 1; r >= 0; r--) {
        const row = rows[r];
        row.set(src);
        row[r] = (row[r] + r + 7) >>> 0;
        src[2] = (src[2] + row[0]) >>> 0;
      }
      return rows;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { return new Keeper(build(k)).sum() | 0; }
    """;

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("rows.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void ACopyIntoARowOfASharedList_BorrowsTheListForTheCopy() {
    Assert.That(Problems(Source), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("rows.mjs", Source).Module!));
    Assert.That(text, Does.Match(@"let source = &?src;\s+let at = ply_list_index\(r, rows\.borrow\(\)\.len\(\)\);\s+ply_view_mut\(&mut rows\.borrow_mut\(\)\[at\], 0, source\.len\(\) as i32\)\s*\.copy_from_slice\(source\)"));
  }

  [TestCase("row.set(rows[1 - r]);", TestName = "ACopyOfARowOfTheSameSharedList_IsRefused")]
  [TestCase("row.set(made(k));", TestName = "ACopyOfWhatACallMakes_IntoARowOfASharedList_IsRefused")]
  public void ACopyIntoARowOfASharedListFromWhatMayBorrowIt_IsRefused(string copy) {
    var source = Source.Replace("row.set(src);", copy, System.StringComparison.Ordinal)
      + "\n/** @param {int32} k @returns {uint32[]} */\nfunction made(k) { return new Uint32Array([k, 1, 2]); }\n";
    Assert.That(Problems(source), Has.Some.Contains("an array a shared list holds written in place"));
  }

}
