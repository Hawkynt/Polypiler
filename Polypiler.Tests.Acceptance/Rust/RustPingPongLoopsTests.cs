using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A loop of a known number of passes that swaps a parameter's array and a new one each pass, built by <c>rustc</c>
/// (asymmetric/hqc.js's <c>Hadamard</c>, #3904): the caller sees the writes into its array and the result, as the
/// interpreter and node do, for an odd and an even number of passes.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustPingPongLoopsTests {

  private const string Source = """
    /** @param {Int32Array} source @returns {Int32Array} */
    function Hadamard(source) {
      let from = source;
      let to = new Int32Array(8);
      for (let pass = 0; pass < PASSES; ++pass) {
        for (let i = 0; i < 4; ++i) {
          /** @type {int32} */
          const even = from[2 * i];
          /** @type {int32} */
          const odd = from[2 * i + 1];
          to[i] = even + odd;
          to[i + 4] = even - odd;
        }
        const swap = from;
        from = to;
        to = swap;
      }
      return from;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const expanded = new Int32Array(8);
      let s = 0;
      for (let q = 0; q < 3; ++q) {
        for (let i = 0; i < 8; ++i) expanded[i] = (i * 3 + k + q) & 7;
        const t = Hadamard(expanded);
        t[0] -= 5;
        for (let i = 0; i < 8; ++i) s = (s * 31 + t[i] + expanded[i] * 7) | 0;
      }
      return s;
    }
    """;


  [TestCase("7", new[] { "2049701583", "426117263", "2039527119" })]
  [TestCase("1", new[] { "1600609995", "323920131", "1599338187" })]
  public async Task APingPongLoop_RunsAsTheInterpreterDoes(string passes, string[] node) {
    var module = JavaScriptFrontend.Import("hadamard.mjs", Source.Replace("PASSES", passes, System.StringComparison.Ordinal)).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [2]), new("run", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(node), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
