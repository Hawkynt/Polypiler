using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A method named <c>Clone</c> that copies its object (asymmetric/hawk.js's SHAKE256, #3223), built by <c>rustc</c>: the copy
/// changed leaves the original as it was, as the interpreter does, where <c>Rc::clone</c> would have shared it.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustTraitMethodNameTests {

  private const string Source = """
    class Counter {
      constructor() {
        /** @type {int32} */
        this.count = 0;
      }
      /** @returns {Counter} */
      Clone() {
        const copy = new Counter();
        copy.count = this.count;
        return copy;
      }
      /** @returns {Counter} */
      bump() { this.count = this.count + 1; return this; }
    }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const a = new Counter(); a.count = n; const b = a.Clone(); const c = b.bump(); c.bump(); return a.count * 10 + b.count; }
    /** @param {int32} n @returns {int32} */
    export function g(n) {
      /** @type {Counter} */
      let a = null;
      if (n > 0) a = new Counter();
      a.count = n;
      const b = a.Clone();
      b.bump();
      return a.count * 10 + b.count;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ACopyMadeByAMethodNamedClone_IsACopy(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("counter.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("f", [3]), new("g", [3])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "35", "34" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
