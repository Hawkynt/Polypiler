using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Elements of a list Rust held no type for, built by <c>rustc</c>: optional numbers, the <c>decoded</c> list of ecc/lt-codes.js
/// that starts as nulls, and arrays of strings, the key grid of classical/playfair.js - a list of the rows of a field, searched
/// by a method. They give what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustCollectionElementTests {

  private const string Source = """
    class Grid {
      constructor() { /** @type {string[][]} */ this.rows = []; }
      /** @param {string} key @returns {void} */
      fill(key) {
        /** @type {string[]} */
        const cells = [];
        for (let i = 0; i < key.length; ++i) cells.push(key[i]);
        /** @type {string[][]} */
        const grid = [];
        for (let i = 0; i < 2; ++i) grid.push([cells[i * 3], cells[i * 3 + 1], cells[i * 3 + 2]]);
        this.rows = grid;
      }
      /** @param {string} c @param {string[][]} m @returns {int32} */
      find(c, m) {
        for (let r = 0; r < m.length; r++) for (let k = 0; k < m[r].length; k++) if (m[r][k] === c) return r * 10 + k;
        return -1;
      }
    }
    /** @param {int32} n @param {int32} k @returns {string} */
    export function decoded(n, k) {
      /** @type {uint8[]} */
      const symbols = [];
      for (let i = 0; i < n; ++i) symbols.push(null);
      for (let i = 0; i < n; i += 2) symbols[i] = (i * k) & 255;
      let missing = 0, sum = 0;
      for (let i = 0; i < symbols.length; ++i) {
        if (symbols[i] === null) missing++;
        else sum = (sum ^ symbols[i]) >>> 0;
      }
      return missing + ":" + sum + ":" + symbols.length;
    }
    /** @param {string} key @param {string} c @returns {string} */
    export function grid(key, c) { const g = new Grid(); g.fill(key); return g.find(c, g.rows) + ":" + g.rows[1][0] + g.rows.length; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ListsOfOptionalNumbersAndOfStringArrays_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("elements.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("decoded", [5, 3]), new("decoded", [0, 1]), new("decoded", [1, 7]), new("grid", ["abcdef", "e"]), new("grid", ["abcdef", "z"])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "2:10:5", "0:0:0", "0:0:1", "11:d2", "-1:d2" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
