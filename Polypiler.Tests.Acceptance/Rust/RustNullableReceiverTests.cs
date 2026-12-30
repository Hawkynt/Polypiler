using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A method of a class with a base class called of a variable that may be null, and of an object that may lack it with an argument
/// that has an effect (#4165), as asymmetric/ml-dsa.js calls <c>keyGenInternal</c> of its algorithm, built by <c>rustc</c>: the
/// function takes the object itself, which the helper that checks for null does not look through the <c>Rc</c> for.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustNullableReceiverTests {

  private const string Source = """
    class Base { constructor() { /** @type {int32} */ this.v = 7; } }
    class Derived extends Base {
      constructor() { super(); /** @type {int32} */ this.w = 2; }
      /** @param {int32} a @returns {int32} */
      only(a) { let s = 0; for (let i = 0; i < a; i++) s += this.w + this.v; return s; }
    }
    /** @param {int32} n @returns {Derived|null} */
    function pick(n) { if (n > 0) return new Derived(); return null; }
    /** @param {int32} n @returns {Base} */
    function make(n) { if (n > 0) return new Derived(); return new Base(); }
    /** @param {int32} n @returns {int32} */
    export function nullable(n) { const o = pick(n); return o.only(n) + o.only(2); }
    /** @param {int32} n @returns {int32} */
    export function lacking(n) { const o = make(n); let c = n; const r = o.only(c++); return r * 10 + c; }
    """;

  /// <summary>Happy path and error path: with the method node's 27 and 92 for 1; without it, and of null, the call traps as the interpreter does.</summary>
  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AReceiverThatMayBeNull_IsCheckedAndBorrowed(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("receiver.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("nullable", [1]), new("lacking", [1]), new("nullable", [0]), new("lacking", [0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected[..2], Is.EqualTo(new[] { "27", "92" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
