using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Arrays of <c>BigInt</c> in Rust (#2496) and rows added to a list before they are filled (#2497), built by
/// <c>rustc</c>: a message schedule in a local array, a state in a field and a matrix built row by row. They give
/// what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustBigIntArrayTests {

  private const string Source = """
    class H {
      constructor() { /** @type {BigInt[]} */ this.h = [1n, 2n, 3n]; }
      /** @param {number} n @returns {number} */
      step(n) {
        /** @type {BigInt[]} */
        const w = new Array(4);
        for (let t = 0; t < 4; ++t) w[t] = BigInt(n + t) << 40n;
        /** @type {BigInt} */
        const first = w[1];
        this.h[0] = BigInt.asUintN(64, this.h[0] + w[3] * first);
        return Number(this.h[0] & 0xFFFFn) + Number(w[0] >> 40n);
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const h = new H(); return h.step(n) + h.step(n + 1); }
    /** @param {number} n @returns {number} */
    export function g(n) {
      /** @type {BigInt[][]} */
      const rows = [];
      for (let r = 0; r < 3; ++r) {
        /** @type {BigInt[]} */
        const cells = new Array(3).fill(0n);
        rows.push(cells);
        for (let c = 0; c < 3; ++c) cells[c] = BigInt(r * 3 + c + n);
      }
      return Number(rows[2][1] * rows[1][2]);
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ArraysOfBigInt_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("big.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [5.0]), new("f", [1000.0]), new("g", [2.0]), new("g", [0.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "13", "2003", "63", "35" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
