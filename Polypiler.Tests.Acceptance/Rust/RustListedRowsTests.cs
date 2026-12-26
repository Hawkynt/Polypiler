using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The round keys of <c>block/darkcrypt-dfc.js</c> in Rust (#3161), built by <c>rustc</c>: a list of the running halves
/// made each round, an element of the array handed back, its rows copies only ever read. It gives what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustListedRowsTests {

  private const string Rounds = """
    /** @param {uint32[]} x @param {uint32[]} y @returns {uint32[]} */
    function xor64(x, y) {
      /** @type {uint32[]} */
      const w = [(x[0] ^ y[0]) >>> 0, (x[1] ^ y[1]) >>> 0];
      return w;
    }
    /** @param {int32} k @returns {uint32[][][]} */
    function keysOf(k) {
      /** @type {uint32[][][]} */
      const keys = new Array(4);
      /** @type {uint32[]} */
      let left = [k, 1];
      /** @type {uint32[]} */
      let right = [2, k];
      for (let r = 0; r < 4; r++) {
        left = xor64(right, left);
        const t = left; left = right; right = t;
        /** @type {uint32[][]} */
        const pair = [left, right];
        keys[r] = pair;
      }
      return keys;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const keys = keysOf(k);
      let s = 0;
      for (let r = 0; r < 4; r++) s = s * 7 + keys[r][0][0] + keys[r][1][1];
      return s;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task RoundKeysOfTheRunningHalves_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("rounds.mjs", Rounds).Module!;
    PrototypeCall[] calls = [new("run", [0]), new("run", [1]), new("run", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "1179", "898", "2526" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
