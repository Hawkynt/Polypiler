using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// One array two variables hold while neither writes it (#3183), the round of asymmetric/cross.js's <c>Sign</c>: a new
/// array filled, taken by a second variable on one path, then only read, kept in a list and packed, until the next round
/// gives the first a new array. Built by <c>rustc</c>, the copy the second takes gives what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustSharedReadArrayTests {

  private const string Source = """
    /** @param {Uint8Array} a @returns {int32} */
    function sum(a) { let s = 0; for (let i = 0; i < a.length; ++i) s = s * 3 + a[i]; return s; }
    /** @param {int32} n @param {boolean} direct @returns {int32} */
    export function f(n, direct) {
      /** @type {Uint8Array[]} */
      const kept = [];
      let total = 0;
      for (let i = 0; i < n; ++i) {
        /** @type {Uint8Array} */
        let packed = null;
        if (!direct) {
          const other = new Uint8Array(2);
          other[0] = i + 7;
          packed = other;
        }
        const bar = new Uint8Array(3);
        for (let j = 0; j < 3; ++j) bar[j] = i * 3 + j;
        if (direct) packed = bar;
        total = total + sum(bar) + sum(packed);
        kept.push(packed);
      }
      for (let i = 0; i < kept.length; ++i) total = total * 5 + sum(kept[i]);
      return total;
    }
    /** @param {int32} n @returns {int32} */
    export function g(n) {
      const a = new Uint8Array(3);
      a[0] = n;
      const b = a;
      const total = sum(b) + a[0] * 7 + b[2] + sum(a);
      a[1] = 9;
      return total * 100 + sum(a);
    }
    /** @param {int32} n @returns {int32} */
    export function h(n) {
      /** @type {Uint8Array[]} */
      const kept = [];
      const w = [new Uint32Array(2)];
      const a = new Uint8Array(2);
      a[0] = n;
      const b = a;
      kept.push(b);
      w[0][1] = 5;
      return sum(a) + b[1] + w[0][1] + kept[0][0];
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ACopyNeitherWritesWhileBothHoldIt_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("shared.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("f", [3, true]), new("f", [3, false]), new("f", [0, true]), new("g", [4]), new("h", [6])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
