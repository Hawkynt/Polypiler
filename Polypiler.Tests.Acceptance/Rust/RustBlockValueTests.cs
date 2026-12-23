using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Statements inside expressions in Rust (#2481), built by <c>rustc</c>: a comma under <c>?:</c> as the call of a
/// lambda, a step under <c>&amp;&amp;</c> in a loop's condition. Both give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustBlockValueTests {

  private const string Source = """
    /** @param {number} n @returns {number} */
    export function f(n) { let steps = n; let c = 0; while (c < 10 && steps-- > 0) c += 3; return c * 100 + steps; }
    /** @param {number} n @returns {number} */
    export function g(n) { let i = 0; let s = 0; const a = [5, 6, 7, 8]; while (i < n) { s = s * 10 + (n > 2 ? a[i++] : (i++, 0)); } return s + i; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task StatementsInsideExpressions_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("block.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [5.0]), new("f", [2.0]), new("g", [3.0]), new("g", [2.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "1201", "599", "570", "2" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
