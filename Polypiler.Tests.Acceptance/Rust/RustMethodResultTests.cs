using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Collections a method returns, in Rust (#2491), built by <c>rustc</c>: the shape of a Cipher generator, whose
/// <c>Result()</c> returns what its override of <c>NextBytes</c> gives, held, lent and chosen. They give what the
/// interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustMethodResultTests {

  private const string Source = """
    class B {
      /** @param {number} count @returns {uint8[]} */
      NextBytes(count) { throw new Error('NextBytes() not implemented'); }
    }
    class G extends B {
      constructor() { super(); /** @type {int32} */ this.size = 0; /** @type {int32} */ this.state = 1; }
      /** @param {number} length @returns {uint8[]} */
      NextBytes(length) {
        /** @type {uint8[]} */ const output = [];
        for (let i = 0; i < length; ++i) { this.state = (this.state * 7 + 3) & 255; output.push(this.state); }
        return output;
      }
      /** @returns {uint8[]} */
      Result() { const size = this.size ? this.size : 3; return this.NextBytes(size); }
    }
    /** @param {uint8[]} l @returns {number} */
    function sum(l) { let s = 0; for (let i = 0; i < l.length; ++i) s += l[i]; return s; }
    /** @param {number} n @returns {number} */
    export function f(n) {
      const g = new G();
      g.size = n;
      /** @type {uint8[]} */ const bytes = g.Result();
      bytes.push(1);
      /** @type {uint8[]} */ const more = n > 2 ? g.NextBytes(2) : g.NextBytes(1);
      return sum(bytes) * 1000 + sum(g.NextBytes(2)) + more.length;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ResultsOfMethods_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("generator.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [0.0]), new("f", [2.0]), new("f", [5.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "86212", "84140", "225269" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
