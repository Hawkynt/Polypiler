using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// JavaScript's <c>Map</c> and <c>Set</c> in Rust (#2788), built by <c>rustc</c>: enumerated in the order of insertion, a
/// key deleted and added again last, a missing key, an empty map, the first and the last entry deleted, a set, and a map
/// a field holds. They give what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustInsertionOrderTests {

  private const string Source = """
    class Profiler {
      constructor() { /** @type {Map<string, number>} */ this.times = new Map(); }
      /** @param {string} name @param {number} t */
      mark(name, t) { this.times.set(name, (this.times.has(name) ? this.times.get(name) : 0) + t); }
      /** @returns {string} */
      report() { let s = ""; for (const [k, v] of this.times) s += k + v; return s; }
    }
    /** @param {number} n @returns {string} */
    export function order(n) { /** @type {Map<string, number>} */ const m = new Map(); m.set("b", 1); m.set("a", n); m.set("c", 3); m.delete("b"); m.set("b", 4); m.set("a", 5); let s = ""; for (const [k, v] of m) s += k + v; return s; }
    /** @param {number} n @returns {string} */
    export function ends(n) { /** @type {Map<string, number>} */ const m = new Map(); m.set("x", n); m.set("y", 2); m.set("z", 3); m.delete("x"); m.delete("z"); let s = ""; for (const k of m.keys()) s += k + m.get(k); return s + m.size; }
    /** @param {number} n @returns {string} */
    export function empty(n) { /** @type {Map<string, number>} */ const m = new Map(); m.set("x", n); const gone = m.delete("x"); const again = m.delete("x"); let s = ""; for (const v of m.values()) s += v; return s + m.size + gone + again + m.has("x"); }
    /** @param {number} n @returns {string} */
    export function set(n) { /** @type {Set<int32>} */ const s = new Set(); s.add(3); s.add(1); s.add(n | 0); s.delete(3); s.add(3); let t = ""; for (const v of s) t += v + ","; return t + s.size + s.has(1); }
    /** @param {number} n @returns {string} */
    export function field(n) { const p = new Profiler(); p.mark("run", n); p.mark("init", 1); p.mark("run", 2); return p.report(); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task MapsAndSetsInTheOrderOfInsertion_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("maps.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("order", [2.0]), new("ends", [1.0]), new("empty", [1.0]), new("set", [2.0]), new("field", [5.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "a5c3b4", "y21", "0truefalsefalse", "1,2,3,3true", "run7init1" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
