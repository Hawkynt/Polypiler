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

  /// <summary>The ping-pong between two parameters and the copy back where the last pass left the result in the other (compression/bzip2.js, #3163).</summary>
  private const string TwoParameters = """
    /** @param {int32[]} p @param {int32[]} q @param {int32} n */
    function sort(p, q, n) {
      /** @type {int32[]} */
      let src = p;
      /** @type {int32[]} */
      let dst = q;
      for (let width = 1; width < n; width *= 2) {
        for (let k = 0; k < n; ++k) dst[k] = src[n - 1 - k] * 2 + width;
        /** @type {int32[]} */
        const swap = src;
        src = dst;
        dst = swap;
      }
      if (src !== p) {
        for (let k = 0; k < n; ++k) p[k] = src[k];
      }
    }
    /** @param {int32} k @param {int32} n @returns {int32} */
    export function run(k, n) {
      const a = new Int32Array(n);
      const b = new Int32Array(n);
      for (let i = 0; i < n; ++i) a[i] = k + i;
      sort(a, b, n);
      return a[0] * 1000 + a[n - 1] * 10 + b[0];
    }
    """;

  [Test]
  public async Task TwoParametersPingPonged_SortAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("two.mjs", TwoParameters).Module!;
    // 2 and 8 take 1 and 3 passes, the result in the other array; 4 takes 2, in the first; 1 takes none.
    PrototypeCall[] calls = [new("run", [1, 2]), new("run", [3, 4]), new("run", [5, 8]), new("run", [7, 1])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  /// <summary>One array as both parameters where no variable is compared: two positions, one array, read and written as one.</summary>
  [Test]
  public async Task OneArrayAsBothParameters_IsWrittenAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("one.mjs", TwoParameters.Replace("if (src !== p) {", "if (n > 2) {").Replace("sort(a, b, n);", "sort(a, a, n); sort(a, b, n);")).Module!;
    PrototypeCall[] calls = [new("run", [1, 2]), new("run", [3, 4]), new("run", [5, 8]), new("run", [7, 1])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  /// <summary>A variable named as the position of another would be is no position: both keep their values.</summary>
  [Test]
  public async Task AVariableNamedAsAPosition_KeepsItsValue() {
    var module = JavaScriptFrontend.Import("named.mjs", TwoParameters.Replace("let dst = q;", "let dst = q; let srcAt = 5; let dstAt = 9;").Replace("* 2 + width;", "* 2 + srcAt; srcAt += dstAt;")).Module!;
    PrototypeCall[] calls = [new("run", [1, 2]), new("run", [3, 4]), new("run", [5, 8]), new("run", [7, 1])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
