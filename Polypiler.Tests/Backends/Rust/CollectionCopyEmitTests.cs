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
  private const string Levels = """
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

  private static string Leveled(string before, string after)
    => Levels.Replace("BEFORE", before, System.StringComparison.Ordinal).Replace("AFTER", after, System.StringComparison.Ordinal);

  [TestCase("let z = 0", "let y = 0", Description = "filled before the copy")]
  [TestCase("base.push(9)", "let y = 0", Description = "changed just before the copy")]
  public void ListsChangedOnlyBeforeTheCopy_AreCopied(string before, string after) {
    var module = JavaScriptFrontend.Import("levels.mjs", Leveled(before, after)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain("base.clone()").And.Contain("rows.clone()"));
  }

  [TestCase("let z = 0", "prev.push(1)", Description = "the copy changed after")]
  [TestCase("let z = 0", "base.push(1)", Description = "the original changed in the loop around")]
  [TestCase("let z = 0", "const row = prevRows[0]; row[0] = 5", Description = "a row of the copy written")]
  public void ListsChangedFromTheCopyOn_AreRefused(string before, string after) {
    var module = JavaScriptFrontend.Import("levels.mjs", Leveled(before, after)).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain("cannot be expressed in Rust"));
  }

}
