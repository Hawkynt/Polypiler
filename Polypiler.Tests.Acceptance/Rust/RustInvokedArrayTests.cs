using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A getter that gives a copy of a field's array or null, <c>this._key ? new Uint8Array(this._key) : null</c> (aead/gift-cofb.js,
/// asymmetric/x25519.js, #2872), built by <c>rustc</c>. It gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustInvokedArrayTests {

  private const string Source = """
    class Inst {
      constructor() { /** @type {uint8[]} */ this._key = null; }
      /** @param {uint8[]} k */
      set key(k) { this._key = k === null ? null : new Uint8Array(k); }
      /** @returns {uint8[]} */
      get key() { return this._key ? new Uint8Array(this._key) : null; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const o = new Inst();
      const none = o.key === null ? 1 : 0;
      o.key = [k & 255, 2];
      const c = o.key;
      c[0] = 9;
      return none * 1000 + o.key[0] * 10 + c[0] + c.length;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AGetterOfACopyOrNull_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("getter.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [5]), new PrototypeCall("run", [300])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "1061", "1451" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
