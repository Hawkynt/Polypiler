using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Steps of an element of an array field of an object two variables hold, in Rust (#3325), built by <c>rustc</c>:
/// prefix and postfix, as a statement and as a value, of integers and of floats, beside a plain struct's; and an index
/// past the end, which reads undefined as in JavaScript. All give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldElementStepTests {

  private const string Source = """
    class Counts {
      constructor() { this.counts = new Int32Array(4); this.weights = new Float64Array(4); this.size = 0; }
      /** @param {int32} s */
      inc(s) { if (this.counts[s] === 0) ++this.size; ++this.counts[s]; }
      /** @param {int32} s @returns {int32} */
      dec(s) { return this.counts[s]--; }
      /** @param {int32} s @returns {int32} */
      pre(s) { return ++this.counts[s]; }
      /** @param {int32} s */
      weigh(s) { this.weights[s]++; }
    }
    class Plain {
      constructor() { this.counts = new Int32Array(2); }
      /** @param {int32} s */
      inc(s) { ++this.counts[s]; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const all = [new Counts(), new Counts()];
      const c = all[k & 1];
      c.inc(k & 3); all[k & 1].inc(k & 3); c.inc(1);
      const was = c.dec(1);
      const now = c.pre(2);
      c.weigh(3); c.weigh(3);
      const p = new Plain(); p.inc(1); p.inc(1);
      let r = was * 1000 + now * 100 + c.size * 10 + c.weights[3];
      r = r * 10 + p.counts[1];
      return k > 8 ? r + c.counts[k] : r;
    }
    """;

  [Test]
  public async Task StepsOfASharedObjectsElements_RunAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("steps.mjs", Source).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [2]), new("run", [9])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "31122", "13222", "NaN" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
