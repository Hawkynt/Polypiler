using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A field of an arbitrary-precision integer in Rust (#2471), built by <c>rustc</c>: the state of a 64-bit linear
/// congruential generator, the shape of the Cipher corpus's random generators, beside a locked table named as a
/// keyword of the edition. Both give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustBigIntFieldTests {

  private const string Source = """
    const GEN = [3, 5, 7];
    class G {
      /** @param {number} seed */
      constructor(seed) { /** @type {bigint} */ this.state = BigInt(seed); }
      /** @returns {number} */
      next() { this.state = (this.state * 6364136223846793005n + 1n) & 0xFFFFFFFFFFFFFFFFn; return Number(this.state >> 33n); }
    }
    /** @param {number} s @returns {number} */
    export function f(s) { const g = new G(s); g.next(); GEN[1] = s; return g.next() + GEN[s % 3]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AGeneratorWithABigIntState_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("gen.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [4.0]), new("f", [0.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "2095590238", "740882969" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
