using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The ping-pong of a merge sort between an array parameter and a new array (#2540), built by <c>rustc</c>:
/// after an odd number of passes the result lies in the new array and is copied back, after an even number in
/// the caller's own, which the passes wrote in place. Both give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustArraySlotsTests {

  private const string Source = """
    /** @param {int32[]} p @param {int32} n */
    function sort(p, n) {
      /** @type {int32[]} */
      let src = p;
      /** @type {int32[]} */
      let dst = new Int32Array(n);
      for (let width = 1; width < n; width *= 2) {
        for (let lo = 0; lo < n; lo += 2 * width) {
          const mid = Math.min(lo + width, n);
          const hi = Math.min(lo + 2 * width, n);
          let a = lo;
          let b = mid;
          for (let k = lo; k < hi; ++k) {
            if (a < mid && (b >= hi || src[a] <= src[b])) { dst[k] = src[a]; ++a; } else { dst[k] = src[b]; ++b; }
          }
        }
        /** @type {int32[]} */
        const swap = src;
        src = dst;
        dst = swap;
      }
      if (src !== p) {
        for (let k = 0; k < n; ++k) p[k] = src[k];
      }
    }
    /** @param {int32} n @param {int32} seed @returns {int32} */
    export function run(n, seed) {
      /** @type {int32[]} */
      const a = new Int32Array(n);
      for (let i = 0; i < n; ++i) a[i] = (i * 7919 + seed) % 101;
      sort(a, n);
      let s = 0;
      for (let i = 0; i < n; ++i) s = (s * 31 + a[i]) | 0;
      return s;
    }
    """;

  [Test]
  public async Task OddAndEvenPasses_SortAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("slots.mjs", Source).Module!;
    // 2 and 8 leaves take 1 and 3 passes, 4 and 16 take 2 and 4, 1 takes none.
    PrototypeCall[] calls = [new("run", [1, 3]), new("run", [2, 5]), new("run", [4, 9]), new("run", [8, 1]), new("run", [16, 42])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
