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
        DECLARE found = MAKE;
        this.search(data, found);
        /** @type {uint8[]} */
        const best = found.best;
        const score = found.score;
        AFTER
        if (best === null || score < 0) throw new Error("none");
        return best;
      }
    }
    /** @returns {Found} */
    function makeFound() { const made = new Found(); made.score = -1; return made; }
    /** @returns {Found} */
    function makeTwice() { const made = new Found(); if (made.score > 5) return new Found(); return made; }
    /** @param {Found} kept */
    function keep(kept) { kept.score = 0; }
    /** @param {Found} kept @param {int32} n */
    function walk(kept, n) { if (n > 0) walk(kept, n - 1); kept.score = n; }
    /** @type {Found} */
    let held = null;
    /** @param {Found} kept */
    function hold(kept) { held = kept; }
    /** @param {number} n @returns {number} */
    export function f(n) { const r = new D().decode(new Uint8Array([n, 2, 3])); return r[0] * 10 + r[1]; }
    """;

  private const string Search = "if (data[0] > found.score) { found.best = data.slice(0, 2); found.score = data[0]; }";

  private static string Shape(string search = Search, string after = "", string make = "new Found()", string declare = "const")
    => Found.ReplaceLineEndings("\n").Replace("SEARCH", search, System.StringComparison.Ordinal).Replace("AFTER", after, System.StringComparison.Ordinal)
      .Replace("MAKE", make, System.StringComparison.Ordinal).Replace("DECLARE", declare, System.StringComparison.Ordinal);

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

  /// <summary>An object a maker function declares, keeps to itself and hands back is made where the function declares it: its array is taken.</summary>
  [Test]
  public void TheArrayOfAnObjectAMakerHandsBack_IsTaken()
    => Assert.That(Emitted(Shape(make: "makeFound()")), Does.Contain(".take()"));

  /// <summary>An object a function the module has keeps to itself, through a call of its own, stays confined.</summary>
  [TestCase("keep(found);", TestName = "AnObjectGivenToAFunctionThatOnlyWritesItsFields_IsTaken")]
  [TestCase("walk(found, 2);", TestName = "AnObjectGivenToAFunctionThatGivesItToItself_IsTaken")]
  public void AnObjectGivenToAFunctionThatKeepsItWhereItIs_IsTaken(string call)
    => Assert.That(Emitted(Shape(search: Search + " " + call)), Does.Contain(".take()"));

  /// <summary>An object the function may not hold alone is never taken from: it is refused, or its array copied where handed back.</summary>
  [TestCase(Search, "", "makeTwice()", "const", TestName = "AnObjectOfAMakerWithTwoReturns_IsNotTakenFrom")]
  [TestCase(Search, "if (score > 9) found = new Found();", "new Found()", "let", TestName = "AnObjectTheVariableMayBeGivenAgain_IsNotTakenFrom")]
  [TestCase(Search + " const g = () => found.score; found.score = g();", "", "new Found()", "const", TestName = "AnObjectAClosureCaptures_IsNotTakenFrom")]
  [TestCase(Search + " hold(found);", "", "new Found()", "const", TestName = "AnObjectAFunctionKeepsElsewhere_IsNotTakenFrom")]
  [TestCase(Search, "if (found === null) return data;", "new Found()", "const", TestName = "AnObjectComparedAsAValue_IsNotTakenFrom")]
  public void AnObjectNotSurelyTheFunctionsOwn_IsNotTakenFrom(string search, string after, string make, string declare) {
    var source = Shape(search, after, make, declare);
    Assert.That(Problems(source).Length > 0 || !Emitted(source).Contains(".take()", System.StringComparison.Ordinal), Is.True);
  }

}
