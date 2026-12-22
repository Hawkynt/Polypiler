using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A variable that names a field's array handed back as a whole, where the field's object is one the function makes and keeps to
/// itself (#2563, ecc/parvaresh-vardy-code.js): nobody can read the field again, so the variable takes the array out of it. Where the
/// object escapes, or the field is read again, a copy would part the variable from the field, and it stays refused.
/// </summary>
[TestFixture]
public sealed class ConfinedTakeEmitTests {

  private static string Emitted(string source) {
    var module = JavaScriptFrontend.Import("found.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("found.mjs", source).Module!).Select(problem => problem.Message)];

  private const string Found = """
    class Found {
      constructor() {
        /** @type {uint8[]} */
        this.best = null;
        /** @type {int32} */
        this.score = -1;
      }
    }
    class D {
      constructor() { /** @type {Found} */ this.last = null; }
      /** @param {uint8[]} data @param {Found} found */
      search(data, found) { SEARCH }
      /** @param {uint8[]} data @returns {uint8[]} */
      decode(data) {
        const found = new Found();
        this.search(data, found);
        /** @type {uint8[]} */
        const best = found.best;
        const score = found.score;
        AFTER
        if (best === null || score < 0) throw new Error("none");
        return best;
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const r = new D().decode(new Uint8Array([n, 2, 3])); return r[0] * 10 + r[1]; }
    """;

  private const string Search = "if (data[0] > found.score) { found.best = data.slice(0, 2); found.score = data[0]; }";

  private static string Shape(string search = Search, string after = "")
    => Found.ReplaceLineEndings("\n").Replace("SEARCH", search, System.StringComparison.Ordinal).Replace("AFTER", after, System.StringComparison.Ordinal);

  [Test]
  public void TheArrayOfAnObjectTheFunctionKeeps_IsTakenWhereItIsHandedBack() {
    var text = Emitted(Shape());
    Assert.That(text, Does.Contain("let best = found.best.borrow_mut().take();"));
    Assert.That(text, Does.Contain("        best\n"));
  }

  /// <summary>A field read again while the variable lives: the variables are read as the field and copied where handed back, nothing taken.</summary>
  [Test]
  public void AnObjectWhoseFieldIsReadAgain_IsNotTakenFrom() {
    var text = Emitted(Shape(after: "const again = found.best; if (again !== null && again.length > 5) return again;"));
    Assert.That(text, Does.Not.Contain(".take()"));
    Assert.That(text, Does.Contain("found.best.borrow().clone()"));
  }

  [TestCase(Search + " this.last = found;", "", TestName = "AnObjectAMethodStoresInAField_IsNotTakenFrom")]
  [TestCase(Search, "this.last = found;", TestName = "AnObjectTheFunctionStoresInAField_IsNotTakenFrom")]
  public void AnObjectOthersMayReach_IsRefused(string search, string after)
    => Assert.That(Problems(Shape(search, after)), Is.Not.Empty);

}
