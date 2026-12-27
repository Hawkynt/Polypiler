using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Lists of arrays in Rust (#2455), built by <c>rustc</c>: rows made by <c>new Array(n)</c> - null until
/// each is set - filled, written in place, read and copied; the arrays a field's list holds written in
/// place; and a row never set, read, which traps with <c>NullReference</c>. All give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustListOfArraysTests {

  private const string Source = """
    /** @param {number} n @returns {number} */
    export function f(n) {
      const rows = new Array(n);
      for (let i = 0; i < n; ++i) rows[i] = [i, i + 1];
      rows[0][1] = 7;
      let s = 0;
      for (let i = 0; i < n; ++i) s += rows[i][1] + rows[i].length;
      const copy = rows[1];
      return s + copy[0];
    }
    class Holder {
      constructor() { /** @type {number[][]} */ this.state = []; for (let i = 0; i < 3; ++i) this.state.push([i, 0]); }
      /** @param {number} i @param {number} v */
      put(i, v) { this.state[i][1] = this.state[i][0] ^ v; }
    }
    /** @param {number} v @returns {number} */
    export function g(v) { const h = new Holder(); h.put(2, v); return h.state[2][1]; }
    /** @returns {number} */
    export function h() { const rows = new Array(2); rows[1] = [4]; return rows[0].length; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ListsOfArrays_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("rows.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [3.0]), new("g", [5.0]), new("h", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "19", "7", "trap: null reference" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
