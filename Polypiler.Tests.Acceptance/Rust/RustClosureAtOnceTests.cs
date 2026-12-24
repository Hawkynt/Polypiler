using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A key setter that picks its schedule by a conditional whose branches are closures called at once (block/magma.js, #2870),
/// built by <c>rustc</c>. It gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustClosureAtOnceTests {

  private const string Source = """
    /** @param {uint8[]} key @returns {uint32[]} */
    function up(key) { const r = new Array(4); for (let i = 0; i < 4; ++i) r[i] = key[i] >>> 0; return r; }
    /** @param {uint8[]} key @returns {uint32[]} */
    function down(key) { const r = new Array(4); for (let i = 0; i < 4; ++i) r[i] = key[3 - i] >>> 0; return r; }
    class Inst {
      constructor() { /** @type {uint8[]} */ this._key = null; /** @type {uint32[]} */ this._rw = null; this.isInverse = false; }
      /** @param {uint8[]} keyBytes */
      set key(keyBytes) {
        if (!keyBytes) { this._key = null; this._rw = null; return; }
        this._key = [...keyBytes];
        this._rw = this.isInverse ? down(new Uint8Array(this._key)) : up(new Uint8Array(this._key));
      }
    }
    /** @param {int32} k @param {boolean} inverse @returns {int32} */
    export function run(k, inverse) {
      const o = new Inst();
      o.isInverse = inverse;
      o.key = [k & 255, 1, 2, 3];
      return o._rw[0] * 100 + o._rw[3];
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task BothBranches_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("once.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [9, false]), new PrototypeCall("run", [9, true]), new PrototypeCall("run", [300, false])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "903", "309", "4403" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
