using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Writes through an array a list holds reach the list in Rust (#2785), built by <c>rustc</c>: an element cleared by
/// index and in a loop over the list, a store into the loop's variable, an empty list, and a list that holds null,
/// which traps where the loop writes through its null element. They give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustElementWriteTests {

  private const string Source = """
    /** @param {number[]} a */
    function clear(a) { for (let i = 0; i < a.length; i++) a[i] = 0; }
    /** @param {number} n @returns {number} */
    export function byIndex(n) { const rows = [[n, 1], [n, 2]]; for (let i = 0; i < rows.length; i++) clear(rows[i]); return rows[0][0] + rows[1][1]; }
    /** @param {number} n @returns {number} */
    export function byLoop(n) { const rows = [[n, 1], [n, 2]]; for (const r of rows) clear(r); return rows[0][0] + rows[1][1]; }
    /** @param {number} n @returns {number} */
    export function stored(n) { const rows = [[n, 1], [n, 2, 3]]; for (const r of rows) { r[0] = r.length + n; } return rows[0][0] * 10 + rows[1][0]; }
    /** @param {number} n @returns {number} */
    export function empty(n) { const rows = [[n, 1]]; rows.pop(); for (const r of rows) clear(r); return rows.length + n; }
    /** @param {number} n @returns {number} */
    export function holed(n) { const rows = new Array(2); rows[0] = [n, 1]; for (const r of rows) clear(r); return n; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task WritesThroughTheElementsOfAList_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("rows.mjs", Source).Module!;
    PrototypeCall[] calls = [new("byIndex", [5.0]), new("byLoop", [5.0]), new("stored", [5.0]), new("empty", [5.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "0", "0", "78", "5" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>Error path: the loop writes through a null element, which traps with <c>NullReference</c> as in node, where it is a TypeError.</summary>
  [Test]
  public async Task AWriteThroughANullElement_TrapsWithNullReference() {
    var module = JavaScriptFrontend.Import("rows.mjs", Source).Module!;
    var outcomes = await RustRun.OutcomesAsync(module, [new("holed", [5.0])], OverflowChecks.Panic);
    Assert.That(outcomes, Is.EqualTo(new[] { "trap: null reference" }));
  }

}
