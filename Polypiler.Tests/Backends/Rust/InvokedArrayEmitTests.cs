using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// An array a closure called where it is made gives back (#2872): aead/gift-cofb.js's and asymmetric/x25519.js's getters
/// <c>return this._key ? new Uint8Array(this._key) : null;</c>, whose branch needs statements and lowers to such a closure.
/// One that makes the array it gives is a new array; one that gives back an array it captures still shares it, and is refused.
/// </summary>
[TestFixture]
public sealed class InvokedArrayEmitTests {

  private const string Refusal = "'an array of the form Invoke'";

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

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("getter.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void AClosureCalledAtOnceThatMakesItsArray_IsNotRefused()
    => Assert.That(Problems(Source), Has.None.Contain(Refusal));

  [Test]
  public void AClosureCalledAtOnceThatGivesACapturedArray_IsRefused()
    => Assert.That(Problems("""
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        const a = new Uint8Array([k & 255, 2]);
        const b = (() => a)();
        b[0] = 7;
        return a[0] + b[0];
      }
      """), Has.Some.Contain("cannot be expressed in Rust"), "the array is shared, not taken for a new one");


}
