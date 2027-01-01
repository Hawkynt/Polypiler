using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Lists that may be null in Rust (#2448), built by <c>rustc</c>: a list field that starts null and is
/// filled, left null, and read while null - which traps with <c>NullReference</c> - gives what the
/// interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustNullableCollectionTests {

  private const string Source = """
    class Holder {
      constructor() { /** @type {number[]|null} */ this._aad = null; }
      /** @param {number} x */
      add(x) { if (this._aad === null) this._aad = []; this._aad.push(x); }
      /** @returns {number} */
      size() { return this._aad !== null ? this._aad.length : -1; }
    }
    /** @param {boolean} fill @returns {number} */
    export function f(fill) {
      const h = new Holder();
      if (fill) { h.add(3); h.add(4); }
      let total = 0;
      if (h._aad !== null) for (const v of h._aad) total += v;
      return h.size() * 100 + total;
    }
    /** @returns {number} */
    export function g() { const h = new Holder(); return h._aad.length; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ListThatMayBeNull_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("nullable.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [true]), new("f", [false]), new("g", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "207", "-100", "trap: null reference" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
