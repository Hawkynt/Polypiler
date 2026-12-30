using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Function values in Rust (#2467), built by <c>rustc</c>: a field that holds one, a closure a constructor
/// makes that captures its object, and function values that take and give arrays and lists - the shape of
/// the Cipher framework's block absorber. All give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFunctionValueTests {

  private const string Source = """
    class Absorber {
      /** @param {function(number[]):void} process */
      constructor(process) { this._process = process; /** @type {number[]} */ this._held = [0.5, 0.5]; }
      /** @param {number} v */
      put(v) { this._held[0] = v; this._held[1] = v * 2; this._process(this._held); }
      /** @param {function(number[], number):number[][]} finalize @returns {number[][]} */
      finish(finalize) { return finalize(this._held.slice(0, 1), 1); }
    }
    class Base { constructor() { this.total = 0; } }
    class Summer extends Base {
      constructor() { super(); this._absorber = new Absorber(block => this._add(block)); }
      /** @param {number[]} block */
      _add(block) { this.total += block[0] + block[1]; }
      /** @param {number} v */
      feed(v) { this._absorber.put(v); }
      /** @returns {number} */
      last() { const rows = this._absorber.finish((held, n) => [held, [n]]); return rows[0][0] * 10 + rows[1][0]; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const s = new Summer(); for (let i = 0; i < n; ++i) s.feed(i); return s.total * 1000 + s.last(); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task FunctionValues_OverObjectsArraysAndLists_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("absorber.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [4.0]), new("f", [0.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "18031", "6" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
