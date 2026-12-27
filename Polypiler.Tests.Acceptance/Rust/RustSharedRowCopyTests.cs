using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A copy into a whole row of a shared list of arrays, built by <c>rustc</c> (block/darkcrypt-khufu512.js,
/// <c>table.set(rawSeed)</c>): it gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustSharedRowCopyTests {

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

  [Test]
  public async Task ACopyIntoARowOfASharedList_RunsAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("rows.mjs", Source).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [5]), new("run", [100000])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "880", "3308", "60700273" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
