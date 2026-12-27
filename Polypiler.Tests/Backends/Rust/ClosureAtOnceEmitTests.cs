using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A closure that captures an array and is called where it is made (#2870): block/magma.js's key setter picks its schedule
/// by <c>this.isInverse ? decryptionKeySchedule(new Uint8Array(this._key)) : keySchedule(...)</c>, whose branches lower to
/// closures called at once. Such a closure runs once and is gone; one kept to be called later is still refused.
/// </summary>
[TestFixture]
public sealed class ClosureAtOnceEmitTests {

  private const string Refusal = "'a closure that captures an array and may outlive the call it is made for'";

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

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("once.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void AClosureCalledWhereItIsMade_IsNotRefused()
    => Assert.That(Problems(Source), Has.None.Contain(Refusal));

  [Test]
  public void AClosureKeptToBeCalledLater_IsRefused()
    => Assert.That(Problems("""
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        const a = new Uint8Array([k & 255, 2]);
        /** @returns {int32} */
        const first = () => a[0];
        /** @type {() => int32} */
        let later = first;
        if (k > 3) later = () => 7;
        return later() + first();
      }
      """), Has.Some.Contain(Refusal));

}
