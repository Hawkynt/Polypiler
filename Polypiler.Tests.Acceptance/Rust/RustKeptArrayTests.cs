using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Arrays a constructor keeps in fields that the caller goes on writing, the linked slots of compression/repair.js
/// (#2838), built by <c>rustc</c>: the caller's writes after the construction, a store, a step in a loop and a call that
/// writes the array, reach the object, and the object's writes reach the caller's reads. Each gives what the interpreter
/// gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustKeptArrayTests {

  private const string Source = """
    class Grammar {
      /** @param {int32[]} symbol @param {int32[]} next */
      constructor(symbol, next) { /** @type {int32[]} */ this.symbol = symbol; /** @type {int32[]} */ this.next = next; /** @type {int32} */ this.seen = 0; }
      /** @param {int32} slot */
      look(slot) { const after = this.next[slot]; if (after !== -1) this.seen = (this.seen + this.symbol[slot] * 10 + this.symbol[after]) | 0; }
      /** @param {int32} slot */
      bump(slot) { this.symbol[slot] = (this.symbol[slot] + 100) | 0; }
    }
    /** @param {int32[]} a @param {int32} v */
    function put(a, v) { a[0] = v; }
    /** @param {int32} k @returns {int32} */
    export function f(k) {
      /** @type {int32[]} */
      const symbol = new Int32Array(4);
      /** @type {int32[]} */
      const next = new Int32Array(4);
      for (let i = 0; i < 4; i++) { symbol[i] = i + k; next[i] = i + 1 < 4 ? i + 1 : -1; }
      const g = new Grammar(symbol, next);
      g.look(0);
      symbol[1] = 7;
      next[1] = 3;
      g.look(1);
      for (let i = 0; i < 4; i++) symbol[i] = (symbol[i] * 2) | 0;
      g.bump(2);
      put(symbol, 9);
      g.look(0);
      let s = 0;
      for (let slot = 0; slot !== -1; slot = next[slot]) s = (s * 7 + symbol[slot]) | 0;
      return (s + g.seen) | 0;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AnArrayTheObjectKeepsAndTheCallerWrites_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("kept.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("f", [3]), new("f", [-2])];
    var expected = System.Array.ConvertAll(calls, entry => PrototypeFixture.InterpretedOutcome(module, entry));
    Assert.That(expected, Is.EqualTo(new[] { "765", "695" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
