using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Arrays of strings that hold null in Rust (#3317), built by <c>rustc</c>: an open-addressing table that marks its
/// empty slots with null and grows, a literal with null and a null element read as a string give what
/// node gives; so does a module one of whose string arrays is joined, split or held in an array, which keeps them all vectors (#3317).
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustNullableStringElementTests {

  private const string Source = """
    class Table {
      constructor() {
        /** @type {string[]} */
        this.keys = new Array(8);
        for (let i = 0; i < 8; ++i) this.keys[i] = null;
        /** @type {string[]} */
        this.marks = new Array(2);
        this.marks[1] = null;
      }
      /** @param {number} k @returns {number} */
      marked(k) { return this.marks[k & 1] === null ? 1 : 0; }
      /** @param {string} key @returns {number} */
      put(key) {
        let slot = key.length & 7;
        while (this.keys[slot] !== null && this.keys[slot] !== key) slot = (slot + 1) & 7;
        this.keys[slot] = key;
        return slot;
      }
      /** @returns {number} */
      grow() {
        const old = this.keys;
        this.keys = new Array(16);
        for (let i = 0; i < 16; ++i) this.keys[i] = null;
        let n = 0;
        for (let i = 0; i < old.length; ++i) if (old[i] !== null) { this.keys[i * 2] = old[i]; ++n; }
        return n;
      }
    }
    /** @param {number} k @returns {number} */
    function local(k) {
      const names = ["a", null, "ccc"];
      let s = 0;
      for (let i = 0; i < names.length; ++i) if (names[i] != null) s += names[i].length;
      return s;
    }
    /** @param {number} k @returns {number} */
    function broken(k) { const names = [null, "b"]; return names[k & 1].length; }
    /** @param {number} k @returns {number} */
    export function run(k) {
      const t = new Table();
      let r = t.put("ab") * 100 + t.put("cd") * 10 + t.put(k > 1 ? "ab" : "xyz");
      r = r * 10 + t.grow();
      r = r * 10 + t.put("ab");
      r = r * 10 + t.marked(k);
      return r * 10 + local(k) + (k > 5 ? broken(k) : 0);
    }
    """;

  [Test]
  public async Task StringArraysThatHoldNull_RunAsNodeDoes() {
    var module = JavaScriptFrontend.Import("table.mjs", Source).Module!;
    PrototypeCall[] calls = [new("run", [1.0]), new("run", [3.0]), new("run", [6.0]), new("run", [7.0])];
    // What node gives; the interpreter holds no null in an array of strings, so node is the oracle here.
    string[] expected = ["2343214", "2322214", "trap: null reference", "2322215"];
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  [TestCase("return count([\"x\", \"yyy\"]) * 10 + (a[1] === null ? 1 : 0);", "40", "41", TestName = "ALiteralLentBesideAnArrayThatHoldsNull_RunsAsNodeDoes")]
  [TestCase("return [\"x\", \"yy\"].join(\"-\").length + (a[1] === null ? 1 : 0);", "4", "trap: null reference", TestName = "AnArrayJoinedBesideOneGivenNull_BuildsAndTrapsAtTheNull")]
  [TestCase("return \"x,yy\".split(\",\")[1].length + (a[1] === null ? 1 : 0);", "2", "trap: null reference", TestName = "AnArraySplitBesideOneGivenNull_BuildsAndTrapsAtTheNull")]
  public async Task StringArraysBesideOneGivenNull(string body, string without, string with) {
    var module = JavaScriptFrontend.Import("beside.mjs", $$"""
      /** @param {string[]} a @returns {int32} */
      function count(a) { let r = 0; for (let i = 0; i < a.length; i++) r += a[i].length; return r; }
      /** @param {int32} n @returns {int32} */
      export function run(n) { const a = ["ab", "c"]; if (n > 2) a[1] = null; {{body}} }
      """).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [4])];
    string[] expected = [without, with];
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
