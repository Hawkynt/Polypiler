using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The variant check of <c>hash/hamsi.js</c> in Rust (#3740), built by <c>rustc</c>: a string compared with a constant of the
/// module, on either side, and a constant chosen by a conditional and lent, after the constant's conversion was inlined. It gives what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustComparedConstantTests {

  /// <summary>The variant check of <c>hash/hamsi.js</c> (#3740): a parameter and a field compared with constant strings.</summary>
  private const string Variant = """
    const SPEC = "specification";
    const SPH = "sphlib";
    class H {
      constructor() { /** @type {string} */ this.variant = SPEC; }
      /** @param {string} value */
      setVariant(value) { if (value !== SPEC && value !== SPH) throw new Error("bad"); this.variant = value; }
      /** @returns {int32} */
      iv() { return this.variant === SPEC ? 1 : 2; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const h = new H(); h.setVariant(k > 0 ? SPH : SPEC); return h.iv() * 10 + (SPH === h.variant ? 1 : 0); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AStringComparedWithAConstant_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("variant.mjs", Variant).Module!;
    PrototypeCall[] calls = [new("run", [0]), new("run", [1])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "10", "21" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
