using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Globals whose first value the module computes, in Rust (#2454), built by <c>rustc</c>: a size, a
/// fraction of it and a table made by calls at load are statics of their values, and the table is
/// written - all give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustGlobalFirstValueTests {

  private const string Source = """
    /** @param {number} a @param {number} b @returns {number} */
    function shl(a, b) { return a << b; }
    /** @returns {Uint8Array} */
    function table() { const t = new Uint8Array(4); for (let i = 0; i < 4; ++i) t[i] = i * 3 + 1; return t; }
    const SIZE = shl(1, 12);
    const HALF = SIZE / 2.5;
    const TABLE = table();
    /** @param {number} i @returns {number} */
    export function f(i) { const before = TABLE[0]; TABLE[0] = 9; const r = SIZE + TABLE[i] + HALF + before; TABLE[0] = before; return r; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ComputedFirstValues_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("tables.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [1.0]), new("f", [3.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "f:40b66b6666666666", "f:40b6716666666666" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
