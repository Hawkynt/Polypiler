using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A field saved in a variable, replaced through a setter and stored back, built by <c>rustc</c> (#4081, asymmetric/dilithium.js's
/// <c>Verify</c>): the method sees the setter's array and the object its old one afterwards, as the interpreter and node do.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustSetterFieldTakeTests {

  private const string Source = """
    class I {
      constructor() {
        /** @type {uint8[]|null} */
        this._s = null;
      }
      /** @param {uint8[]} b */
      set s(b) { this._s = b ? b.slice() : null; }
      /** @returns {int32} */
      result() { return this._s ? this._s[0] : -1; }
      /** @param {uint8[]} b @returns {boolean} */
      verify(b) { const prev = this._s; this.s = b; const v = this.result() === 1; this._s = prev; return v; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const i = new I(); i.s = new Uint8Array([k]); const a = i.verify(new Uint8Array([1])); return (a ? 10 : 0) + i.result(); }
    """;

  [Test]
  public async Task AFieldReplacedThroughASetterAndRestored_RunsAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("setter.mjs", Source).Module!;
    PrototypeCall[] calls = [new("run", [5]), new("run", [1])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "15", "11" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  private const string Reset = """
    class H {
      constructor() { this._s = new Int32Array([7, 1, 2, 3]); }
      reset() { this._s = new Int32Array(2); }
      /** @returns {int32} */
      g() { const s = this._s; this.reset(); s[1] = 9; return s[0] * 100 + s[1] * 10 + this._s.length + this._s[1]; }
    }
    /** @returns {int32} */
    export function run() { const h = new H(); const k = h; return k.g(); }
    """;

  /// <summary>
  /// A method that gives the field another array while a variable holds the old one (#4081): the variable keeps the old array,
  /// its writes stay there, and the field holds the new one - 790 + 2 + 0, as node gives.
  /// </summary>
  [Test]
  public async Task AFieldReplacedByAMethodWhileAVariableHoldsTheOldArray_RunsAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("reset.mjs", Reset).Module!;
    PrototypeCall[] calls = [new("run", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "792" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
