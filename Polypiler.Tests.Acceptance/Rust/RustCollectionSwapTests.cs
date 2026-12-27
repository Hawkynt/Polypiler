using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A collection two variables hold in turn (#2669), built by <c>rustc</c>: the Feistel halves of block/magenta.js
/// (<c>left = right; right = next;</c>) and the merge buffers of compression/tans.js swapped through a third variable
/// in a loop. Each read that the variable's next value follows moves the collection; the results are the interpreter's.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustCollectionSwapTests {

  private const string Halves = """
    /** @param {number[]} a @param {number[]} b @returns {number[]} */
    function mix(a, b) { const r = []; for (let i = 0; i < a.length; i++) r.push((a[i] ^ (b[i] * 3 + 1)) & 255); return r; }
    /** @param {number} n @param {number} size */
    export function feistel(n, size) {
      /** @type {number[]} */ let left = [];
      /** @type {number[]} */ let right = [];
      for (let i = 0; i < size; i++) { left.push(i + n); right.push(i * 7); }
      for (let round = 0; round < 4; round++) { const next = mix(left, right); left = right; right = next; }
      const out = left.concat(right);
      let s = 0; for (let i = 0; i < out.length; i++) s = (s * 31 + out[i]) % 1000003;
      return s;
    }
    """;

  private const string Buffers = """
    /** @param {number} n */
    export function sort(n) {
      /** @type {number[]} */ let keys = [];
      /** @type {number[]} */ let other = new Array(n);
      for (let i = 0; i < n; i++) keys.push((i * 37 + 11) % 17 + 0.5);
      for (let width = 1; width < n; width *= 2) {
        for (let lo = 0; lo < n; lo += 2 * width) {
          const mid = Math.min(lo + width, n); const hi = Math.min(lo + 2 * width, n);
          let a = lo; let b = mid;
          for (let k = lo; k < hi; k++) { if (a < mid && (b >= hi || keys[a] <= keys[b])) { other[k] = keys[a]; a++; } else { other[k] = keys[b]; b++; } }
        }
        const swap = keys; keys = other; other = swap;
      }
      let s = 0; for (let i = 0; i < keys.length; i++) s = s * 3 + keys[i];
      return s;
    }
    """;

  private const string Guarded = """
    export function guarded() { /** @type {number[]} */ let a = [1, 2]; /** @type {number[]} */ let b = []; try { b = a; a = [3]; } finally { b.push(0); } return a.length * 100 + b.length * 10 + a[0]; }
    """;

  private static async Task Runs(string source, params PrototypeCall[] calls) {
    var imported = JavaScriptFrontend.Import("swap.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    var module = imported.Module!;
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  [Test]
  public Task FeistelHalves_TakeEachOthersPlace() => Runs(Halves, new("feistel", [3.0, 8.0]), new("feistel", [0.0, 1.0]), new("feistel", [5.0, 0.0]));

  [Test]
  public Task MergeBuffers_SwappedThroughAThirdVariable() => Runs(Buffers, new("sort", [9.0]), new("sort", [1.0]), new("sort", [0.0]));

  [Test]
  public Task AListMovedInATry() => Runs(Guarded, new PrototypeCall("guarded", []));

}
