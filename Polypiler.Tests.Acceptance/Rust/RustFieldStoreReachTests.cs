using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A variable that names a field's array across a call that makes another object of its class and absorbs through
/// a closure (#2670), the shape of PBKDF1's <c>Result</c>, built by <c>rustc</c>: the variable is read as the field,
/// and an empty salt, one of one byte and one of three give what node and the interpreter give.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldStoreReachTests {

  private const string Source = """
    class Absorber {
      /** @param {function(uint8[]): void} process */
      constructor(process) { this.process = process; }
      /** @param {uint8[]} data @returns {void} */
      absorb(data) { this.process(data); }
    }
    class Hash {
      constructor() { /** @type {int32} */ this.h = 1; this.absorber = new Absorber((block) => { for (let i = 0; i < block.length; i++) this.h = (this.h * 31 + block[i]) | 0; }); }
      /** @param {uint8[]} data @returns {int32} */
      digest(data) { this.absorber.absorb(data); return this.h; }
    }
    class Kdf {
      constructor() { /** @type {uint8[]} */ this.salt = SALT; /** @type {int32} */ this.rounds = 2; }
      /** @param {uint8[]} s @returns {void} */
      setSalt(s) { this.salt = s; }
      /** @returns {int32} */
      count() { return this.rounds + this.salt.length; }
      /** @param {uint8[]} s @param {int32} n @returns {int32} */
      derive(s, n) { const fresh = new Kdf(); const hash = new Hash(); let h = hash.digest(s) + fresh.rounds; for (let i = 0; i < s.length; i++) h = (h * 7 + s[i] * n) | 0; return h; }
      /** @returns {int32} */
      result() {
        const slt = this.salt;
        const n = this.count();
        return this.derive(slt, n);
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const a = new Kdf(); const b = a; const r1 = (k % 2 == 0 ? a : b).result(); b.setSalt([k & 255, 4]); return (r1 * 7 + a.result()) | 0; }
    """;

  // What node gives for run(0), run(1), run(5) and run(255).
  [TestCase("[]", "47420", "48967", "55155", "441905")]
  [TestCase("[7]", "49506", "51053", "57241", "443991")]
  [TestCase("[1, 2, 3]", "74046128", "74047675", "74053863", "74440613")]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task TheSaltNamedAcrossTheDerivation_RunsAsNodeAndTheInterpreterDo(string salt, params string[] node) {
    var module = JavaScriptFrontend.Import("kdf.mjs", Source.Replace("SALT", salt, System.StringComparison.Ordinal)).Module!;
    PrototypeCall[] calls = [new("run", [0]), new("run", [1]), new("run", [5]), new("run", [255])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(node), "the interpreter");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
