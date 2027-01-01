using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A method of a class something derives from that hands its object to a constructor (#2475), the Cipher framework's
/// inherited <c>CreateInstance</c>, built by <c>rustc</c>, beside an array of a shared list reached through two fields
/// and written in place. Both give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustHierarchySelfTests {

  private const string Source = """
    class Perm {
      constructor() { /** @type {number[][]} */ this.S = [[1, 2], [3, 4]]; }
    }
    class Inst {
      /** @param {Base} algo */
      constructor(algo) { this.algo = algo; this.perm = new Perm(); }
      /** @param {number} k @returns {number} */
      run(k) { this.perm.S[1] = [k, k + 1]; this.perm.S[0][0] = k * 3; return this.algo.n() * 100 + this.perm.S[0][0] + this.perm.S[1][1]; }
    }
    class Base {
      /** @returns {number} */
      n() { return 1; }
      /** @returns {Inst} */
      make() { return new Inst(this); }
    }
    class A extends Base { /** @returns {number} */ n() { return 2; } /** @returns {Inst} */ make() { const i = new Inst(this); i.perm.S[1][0] = 7; return i; } }
    class B extends Base { /** @returns {number} */ n() { return 3; } }
    /** @param {number} k @returns {number} */
    export function f(k) { /** @type {Base} */ let b = new B(); if (k > 0) b = new A(); return b.make().run(k); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AnInheritedMethodThatPassesItsObjectOn_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("hierarchy.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [5.0]), new("f", [0.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "221", "301" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
