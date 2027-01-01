using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The state array of a VMPC-shaped keystream step in Rust (#2478), built by <c>rustc</c>: an operand the IR binds to
/// the field, read as the field where the step touches it otherwise. It gives what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldReborrowTests {

  private const string Source = """
    const OpCodes = {
      /** @param {number} value @returns {uint8} */
      ToByte(value) { return value & 0xFF; }
    };
    class V {
      constructor() { /** @type {uint8[]} */ this.P = [3, 0, 2, 1]; /** @type {uint8} */ this.n = 0; /** @type {uint8} */ this.s = 0; }
      /** @returns {number} */
      step() {
        const pn = this.P[OpCodes.ToByte(this.n) & 3];
        this.s = this.P[OpCodes.ToByte(this.s + pn) & 3];
        const ps = this.P[OpCodes.ToByte(this.s) & 3];
        const z = this.P[OpCodes.ToByte(this.P[OpCodes.ToByte(ps) & 3] + 1) & 3];
        this.P[OpCodes.ToByte(this.n) & 3] = ps;
        this.P[OpCodes.ToByte(this.s) & 3] = pn;
        this.n = OpCodes.ToByte(this.n + 1) & 3;
        return z;
      }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const v = new V(); const w = v; let r = 0; for (let i = 0; i < k; ++i) r = r * 4 + (i % 2 == 0 ? v : w).step(); return r; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AKeystreamStepOverAFieldArray_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("vmpc.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [6.0]), new("f", [1.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "3965", "3" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
