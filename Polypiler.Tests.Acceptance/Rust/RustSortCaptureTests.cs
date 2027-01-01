using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A sort comparator that captures a table written before it, built by <c>rustc</c> (#4135): the order node gives, of an index sort
/// by a table (asymmetric/classic-mceliece.js) and of the stable sort of a list (asymmetric/ntru.js).
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustSortCaptureTests {

  private const string Source = """
    /** @param {int32} n @returns {int32} */
    export function byValue(n) {
      /** @type {int32[]} */
      const order = new Array(4);
      for (let i = 0; i < 4; ++i) order[i] = i;
      const value = new Float64Array(4);
      for (let i = 0; i < 4; ++i) value[i] = (i * n) % 4;
      order.sort(function (a, b) {
        if (value[a] !== value[b]) return value[a] < value[b] ? -1 : 1;
        return a < b ? -1 : (a > b ? 1 : 0);
      });
      return order[0] * 1000 + order[1] * 100 + order[2] * 10 + order[3];
    }
    /** @param {int32} n @returns {int32} */
    export function signed(n) {
      /** @type {int32[]} */
      const s = [3, -1, 2, -5];
      s[0] = n;
      s.sort(function (a, b) { return a < b ? -1 : (a > b ? 1 : 0); });
      return s[0] * 1000 + s[1] * 100 + s[2] * 10 + s[3];
    }
    """;

  private const string NullableKeys = """
    class H {
      constructor() { /** @type {float64[]} */ this.xs = []; }
      /** @param {float64} v */
      add(v) { this.xs.push(v); }
      clear() { this.xs = null; }
    }
    /** @param {int32} n @returns {int32} */
    export function keys(n) {
      const h = new H(); h.add(n); h.add(1);
      const k = new Float64Array(4);
      for (let i = 0; i < 4; ++i) k[i] = (i * n) % 5;
      k.sort();
      const m = h.xs.length;
      if (n > 100) h.clear();
      return k[0] * 1000 + k[1] * 100 + k[2] * 10 + k[3] + m;
    }
    """;

  private const string Keys = """
    class H {
      constructor() { /** @type {float64[]} */ this.xs = []; }
      /** @param {float64} v */
      add(v) { this.xs.push(v); }
    }
    /** @param {int32} n @returns {int32} */
    export function keys(n) {
      const h = new H(); h.add(n); h.add(1);
      const k = new Float64Array(4);
      for (let i = 0; i < 4; ++i) k[i] = (i * n) % 5;
      k.sort();
      return k[0] * 1000 + k[1] * 100 + k[2] * 10 + k[3] + h.xs.length;
    }
    """;

  [Test]
  public async Task AComparatorReadingATableWrittenBefore_SortsAsNodeDoes() {
    var module = JavaScriptFrontend.Import("sort.mjs", Source).Module!;
    PrototypeCall[] calls = [new("byValue", [3]), new("byValue", [2]), new("signed", [0]), new("signed", [-9])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "321", "213", "-5098", "-9508" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  /// <summary>The default sort of a typed array whose copy is a shared list (compression/lzwl.js), also one that may be null (asymmetric/classic-mceliece.js): the order node gives.</summary>
  [Test]
  public async Task TheSortOfATypedArrayWhoseCopyIsShared_SortsAsNodeDoes() {
    foreach (var source in new[] { Keys, NullableKeys }) {
      var module = JavaScriptFrontend.Import("keys.mjs", source).Module!;
      PrototypeCall[] calls = [new("keys", [3]), new("keys", [2])];
      var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
      Assert.That(expected, Is.EqualTo(new[] { "136", "126" }), "what node gives");
      Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
    }
  }

}
