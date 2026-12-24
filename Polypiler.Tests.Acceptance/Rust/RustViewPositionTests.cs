using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A written view whose positions read its array, <c>b.subarray(n, n + 4).fill(7)</c> of crypto/rfc3211wrap.js (#2845), built by
/// <c>rustc</c>: the positions are bound before the view borrows the array, and the result is the interpreter's, which is node's.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustViewPositionTests {

  [TestCase("const b = new Uint8Array(8);")]
  [TestCase("/** @type {uint8[]} */\n  let b = null;\n  b = new Uint8Array(8);")]
  public async Task AWrittenViewWhosePositionsReadItsArray_RunsAsTheInterpreterDoes(string declare) {
    var imported = JavaScriptFrontend.Import("view.mjs", $$"""
      /** @param {int32} n @returns {int32} */
      export function f(n) {
        {{declare}}
        const v = b.subarray(n, n + 4);
        v.fill(7);
        return b[n + 1] + b[0] * 10;
      }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("f", [0]), new("f", [2]), new("f", [6])];
    var expected = System.Array.ConvertAll(calls, entry => PrototypeFixture.InterpretedOutcome(module, entry));
    Assert.That(expected, Is.EqualTo(new[] { "77", "7", "7" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
