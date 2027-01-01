using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A list variable given the list another variable holds, <c>let kmaterial = k;</c> (block/kalyna.js) or one of two,
/// <c>const source = inverse ? a : b;</c> (modes/ffx.js): where the function changes neither and the elements are values,
/// the variable takes a copy, which nobody can tell from the one list .NET has (#2669); otherwise it stays refused.
/// </summary>
[TestFixture]
public sealed class CollectionCopyEmitTests {

  private const string Source = """
    /** @param {BigInt[]} l @returns {BigInt} */
    function sum(l) { let s = 0n; for (let i = 0; i < l.length; i++) s += l[i]; return s; }
    /** @param {int32} k @returns {number} */
    export function f(k) {
      const a = [BigInt(k), 2n];
      const b = [3n, BigInt(k) * 2n];
      let total = 0n;
      for (let r = 0; r < 3; r++) {
        TAKE;
        CHANGE;
        total += sum(c) + sum(a);
      }
      return Number(total);
    }
    """;

  private static string Shape(string take, string change) => Source.Replace("TAKE", take, System.StringComparison.Ordinal).Replace("CHANGE", change, System.StringComparison.Ordinal);

  [TestCase("let c = a; if (r % 2 !== 0) c = b", "total += BigInt(a.length)", Description = "a variable, then another (kalyna)")]
  [TestCase("const c = r % 2 !== 0 ? a : b", "total += BigInt(a.length)", Description = "one of two (ffx)")]
  public void AListNobodyChanges_IsCopied(string take, string change) {
    var module = JavaScriptFrontend.Import("copy.mjs", Shape(take, change)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain(".clone()"));
  }

  [TestCase("let c = a; if (r % 2 !== 0) c = b", "c.push(1n)", Description = "the copy changed")]
  [TestCase("let c = a; if (r % 2 !== 0) c = b", "a.push(1n)", Description = "the original changed")]
  [TestCase("const c = r % 2 !== 0 ? a : b", "b[0] = 3n", Description = "one of two changed")]
  public void AListOneOfTheTwoChanges_IsRefused(string take, string change) {
    var module = JavaScriptFrontend.Import("copy.mjs", Shape(take, change)).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain("cannot be expressed in Rust"));
  }

  /// <summary>
  /// The levels of compression/zstd.js's <c>packageMergeLengths</c> (#3288): a list of numbers and a list of arrays filled
  /// before they are copied, <c>BEFORE</c> just before, and each level's lists moved in after; <c>AFTER</c> in the loop around.
  /// </summary>
  private const string WeightedLevels = """
    /** @param {int32} k @returns {number} */
    export function g(k) {
      /** @type {float64[]} */
      const base = [];
      /** @type {int32[][]} */
      const rows = [];
      for (let i = 0; i < 4; i++) {
        base.push(k + i);
        /** @type {int32[]} */
        const single = [i];
        rows.push(single);
      }
      BEFORE;
      /** @type {float64[]} */
      let prev = base;
      /** @type {int32[][]} */
      let prevRows = rows;
      for (let level = 0; level < 3; level++) {
        /** @type {float64[]} */
        const next = [];
        /** @type {int32[][]} */
        const nextRows = [];
        for (let i = 0; i + 1 < prev.length; i += 2) {
          next.push(prev[i] + prev[i + 1]);
          nextRows.push(prevRows[i].concat(prevRows[i + 1]));
        }
        for (let i = 0; i < base.length; i++) {
          next.push(base[i]);
          nextRows.push(rows[i]);
        }
        AFTER;
        prev = next;
        prevRows = nextRows;
      }
      let total = 0;
      for (let i = 0; i < prev.length; i++) {
        /** @type {int32[]} */
        const r = prevRows[i];
        total += prev[i] + r.length * 100 + r[0];
      }
      return total;
    }
    """;

  private static string Weighted(string before, string after)
    => WeightedLevels.Replace("BEFORE", before, System.StringComparison.Ordinal).Replace("AFTER", after, System.StringComparison.Ordinal);

  /// <summary>
  /// A list filled, then handed to a second variable at the top of the function, which takes fresh lists from then on
  /// (compression/zstd.js, packageMergeLengths, #3166): only what follows the copy counts, and rows of values copy as well.
  /// </summary>
  private const string Levels = """
    /** @param {int32} n @returns {number} */
    export function f(n) {
      /** @type {int32[][]} */
      const base = [];
      for (let i = 0; i < 3; ++i) { /** @type {int32[]} */ const single = [n + i]; base.push(single); }
      BEFORE;
      /** @type {int32[][]} */
      let prev = base;
      for (let level = 0; level < 2; ++level) {
        /** @type {int32[][]} */
        const next = [];
        for (let i = 0; i + 1 < prev.length; i += 2) next.push(prev[i].concat(prev[i + 1]));
        for (let i = 0; i < base.length; ++i) next.push(base[i]);
        prev = next;
      }
      AFTER;
      let s = 0;
      for (let k = 0; k < prev.length; ++k) { const row = prev[k]; for (let m = 0; m < row.length; ++m) s += row[m] * (k + 1); }
      return s;
    }
    """;

  private static string Leveled(string before, string after)
    => Levels.Replace("BEFORE", before, System.StringComparison.Ordinal).Replace("AFTER", after, System.StringComparison.Ordinal);

  [TestCase("let z = 0", "let y = 0", Description = "filled before the copy")]
  [TestCase("base.push(9)", "let y = 0", Description = "changed just before the copy")]
  public void ListsChangedOnlyBeforeTheCopy_AreCopied(string before, string after) {
    var module = JavaScriptFrontend.Import("levels.mjs", Weighted(before, after)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain("base.clone()").And.Contain("rows.clone()"));
  }

  [TestCase("let z = 0", "prev.push(1)", Description = "the copy changed after")]
  [TestCase("let z = 0", "base.push(1)", Description = "the original changed in the loop around")]
  [TestCase("let z = 0", "const row = prevRows[0]; row[0] = 5", Description = "a row of the copy written")]
  public void ListsChangedFromTheCopyOn_AreRefused(string before, string after) {
    var module = JavaScriptFrontend.Import("levels.mjs", Weighted(before, after)).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain("cannot be expressed in Rust"));
  }

  [TestCase("base.push([n])", "s0()", Description = "the original changed just before the copy")]
  [TestCase("s0()", "s0()", Description = "nothing changed")]
  public void AListFilledThenCopiedOnce_IsCopied(string before, string after) {
    var module = JavaScriptFrontend.Import("copy.mjs", LevelShape(before, after)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Match(@"let mut prev: Vec<Vec<\w+>> = base\.clone\(\);"));
  }

  [TestCase("base.push([n])", Description = "the original changed just after the copy")]
  [TestCase("base[0][0] = n", Description = "a row of the original written")]
  [TestCase("prev[0][0] = n", Description = "a row of the copy written")]
  [TestCase("{ const r = base[1]; r[0] = n; }", Description = "a row written through a variable")]
  [TestCase("bump(base[0])", Description = "a row handed to a call")]
  public void AListFilledThenCopiedOnce_ChangedAfter_IsRefused(string after) {
    var module = JavaScriptFrontend.Import("copy.mjs", LevelShape("s0()", after)).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain("cannot be expressed in Rust"));
  }

  private static string LevelShape(string before, string after) => """
    /** @returns {void} */
    function s0() { }
    /** @param {int32[]} r */
    function bump(r) { r[0] = r[0] + 1; }

    """ + Leveled(before, after);

  /// <summary>
  /// A copied list has rows of its own: a row that leaves the list by any way another name could write it by keeps the list
  /// refused (#3166), one only read does not.
  /// </summary>
  [TestCase("o.push(prev[0]); o[0][0] = n;", true, TestName = "ARowPutIntoAnotherList_KeepsTheListRefused")]
  [TestCase("o[0] = prev[0]; o[0][0] = n;", true, TestName = "ARowSetInAnotherListThatIsWritten_KeepsTheListRefused")]
  [TestCase("o.push(prev[0]); set(o[1]);", true, TestName = "ARowPutIntoAnotherListAFunctionWrites_KeepsTheListRefused")]
  [TestCase("o.push(prev[0]);", false, TestName = "ARowPutIntoAnotherListOnlyRead_LetsTheListBeCopied")]
  [TestCase("const r = prev[0], q = r; q[0] = n;", true, TestName = "ARowUnderTwoNames_KeepsTheListRefused")]
  [TestCase("const r = n > 1 ? prev[0] : prev[1]; r[0] = n;", true, TestName = "OneOfTwoRowsWritten_KeepsTheListRefused")]
  [TestCase("for (const r of prev) r[0] = n;", true, TestName = "ARowALoopWrites_KeepsTheListRefused")]
  [TestCase("first(prev)[0] = n;", true, TestName = "ARowAFunctionPicks_KeepsTheListRefused")]
  [TestCase("clear(prev);", true, TestName = "AListWhoseRowsAFunctionWrites_KeepsTheListRefused")]
  [TestCase("set(prev[0]);", true, TestName = "ARowAFunctionWrites_KeepsTheListRefused")]
  [TestCase("o[0][0] = total(prev) + read(prev[1]);", false, TestName = "RowsFunctionsOnlyRead_LetTheListBeCopied")]
  [TestCase("const r = prev[1]; o[0][0] = r[0] + r.length;", false, TestName = "ARowReadUnderAName_LetsTheListBeCopied")]
  public void ACopiedListOfRows(string use, bool refused) {
    var problems = RustCrates.Check(JavaScriptFrontend.Import("rows.mjs", """
      /** @param {int32[][]} l @returns {int32[]} */
      function first(l) { return l[0]; }
      /** @param {int32[][]} l */
      function clear(l) { l[0][0] = 0; }
      /** @param {int32[]} r */
      function set(r) { r[0] = 7; }
      /** @param {int32[]} r @returns {int32} */
      function read(r) { return r[0]; }
      /** @param {int32[][]} l @returns {int32} */
      function total(l) { let s = 0; for (let i = 0; i < l.length; ++i) s = (s + l[i][0]) | 0; return s; }
      /** @param {int32} n @returns {int32} */
      export function f(n) {
        /** @type {int32[][]} */
        const base = [];
        base.push(new Int32Array(2));
        base.push(new Int32Array(2));
        /** @type {int32[][]} */
        const o = [];
        o.push(new Int32Array(1));
        const prev = base;
        USE
        return base[0][0] * 10 + prev[1][0] + o[0][0];
      }
      """.Replace("USE", use, System.StringComparison.Ordinal)).Module!).Select(problem => problem.Message).ToArray();
    Assert.That(problems, refused ? Is.Not.Empty : Is.Empty);
  }

}
