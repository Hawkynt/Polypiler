using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A list searched for the element of a loop named <c>element</c>, <c>unknown.indexOf(erasurePositions[e])</c> of
/// ecc/online-code.js (#2814), built by <c>rustc</c>: integers, floating-point numbers and objects, a missing value and an empty
/// list. It gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustSearchClosureTests {

  private const string Source = """
    class P { constructor() { /** @type {int32} */ this.v = 1; } }
    /** @param {int32} n @returns {string} */
    export function run(n) {
      /** @type {int32[]} */ const xs = [n, 2, n, 3, 2];
      /** @type {int32[]} */ const seen = [];
      for (const element of xs) if (seen.indexOf(element) < 0) seen.push(element);
      /** @type {number[]} */ const fs = [0.5, n / 2, 0.5];
      /** @type {number[]} */ const floats = [];
      for (const element of fs) if (!floats.includes(element)) floats.push(element);
      /** @type {P[]} */ const ps = [new P(), new P(), new P()];
      let found = 0;
      for (const element of ps) found += ps.indexOf(element);
      /** @type {int32[]} */ const none = [];
      let s = "";
      for (let i = 0; i < seen.length; i++) s += seen[i] + ",";
      return s + "|" + floats.length + "|" + found + "|" + none.indexOf(n) + seen.indexOf(99);
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AListSearchedForAnElementOfALoop_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("search.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [2])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "1,2,3,|1|3|-1-1", "2,3,|2|3|-1-1" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
