using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A row of a shared list a call gives, read in place, built by <c>rustc</c> (#4120): the call counts its runs, so a bounds check
/// that ran it again would show in the count, as node gives it.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustListRowOnceTests {

  private const string Source = """
    class C {
      constructor() { this.n = 0; this.rows = [new Uint8Array([1, 2]), null]; }
      r() { this.n++; return this.rows; }
    }
    /** @param {Uint8Array} a @returns {int32} */
    function sum(a) { return a[0] + a[1]; }
    /** @returns {int32} */
    export function isNull() { const c = new C(); const d = c; return (d.r()[1] === null ? 100 : 0) + c.n; }
    /** @returns {int32} */
    export function lent() { const c = new C(); const d = c; return sum(d.r()[0]) * 10 + c.n; }
    /** @returns {int32} */
    export function held() { const c = new C(); const l = c.rows; return (l[1] === null ? 100 : 0) + sum(l[0]); }
    """;

  [Test]
  public async Task ARowOfAListACallGives_RunsTheCallOnce() {
    var module = JavaScriptFrontend.Import("slot.mjs", Source).Module!;
    PrototypeCall[] calls = [new("isNull", []), new("lent", []), new("held", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "101", "31", "103" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
