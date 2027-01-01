using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A copy from an array a field may hold, built by <c>rustc</c>: aead/orange.js's <c>state.set(this._nonce, 0)</c>, whose
/// borrow of the field's cell is bound before the source. It gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustViewCopyGuardTests {

  private const string Source = """
    class Holder {
      constructor() { /** @type {uint8[]} */ this._nonce = null; }
      /** @param {uint8[]} bytes */
      set nonce(bytes) { this._nonce = bytes === null ? null : new Uint8Array(bytes); }
      /** @returns {uint8[]} */
      start() {
        const state = new Uint8Array(4);
        if (!this._nonce) throw new Error("no nonce");
        state.set(this._nonce, 1);
        return state;
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const h = new Holder();
      h.nonce = [k & 255, 2];
      const s = h.start();
      return s[0] * 1000 + s[1] * 10 + s[2] + s[3];
    }
    /** @returns {int32} */
    export function none() {
      try { return new Holder().start().length; } catch (e) { return -1; }
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ACopyFromAFieldThatMayBeNull_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("guard.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [7]), new PrototypeCall("run", [300]), new PrototypeCall("none", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
