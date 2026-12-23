using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A field holding an object or a string read as the argument of a call that writes it, check(sym.prev) of
/// compression/sequitur.js (#2826), built by <c>rustc</c>: a node the callee unlinks, a string it writes, and a callee that
/// reaches no such field. Each runs without a borrow panic and gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldArgumentTests {

  private const string Source = """
    class N {
      constructor() { /** @type {N} */ this.prev = null; /** @type {string} */ this.tag = "n"; /** @type {int32} */ this.v = 1; }
    }
    class G {
      constructor() { /** @type {N} */ this.last = null; /** @type {int32} */ this.count = 0; }
      /** @param {N} p @returns {void} */
      unlink(p) { if (p !== null && this.last !== null) this.last.prev = null; }
      /** @param {string} t @returns {void} */
      retag(t) { if (this.last !== null) this.last.tag = t + "!"; }
      /** @param {N} p @returns {void} */
      count1(p) { if (p !== null) this.count++; }
      /** @param {int32} k @returns {void} */
      add(k) { const n = new N(); n.v = k; n.prev = this.last; this.last = n; CALL; }
    }
    /** @param {int32} k @returns {int32} */
    export function f(k) { const g = new G(); g.add(k); g.add(k + 1); return g.count + (g.last.prev === null ? 10 : 0) + g.last.tag.length; }
    """;

  [TestCase("this.unlink(n.prev)", "11", OverflowChecks.Panic)]
  [TestCase("this.retag(n.tag)", "2", OverflowChecks.Panic)]
  [TestCase("this.count1(n.prev)", "2", OverflowChecks.Wrap)]
  public async Task AFieldReadAsTheArgumentOfACallThatWritesIt_RunsAsTheInterpreterDoes(string call, string result, OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("links.mjs", Source.Replace("CALL", call, System.StringComparison.Ordinal));
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("f", [3])];
    var expected = System.Array.ConvertAll(calls, entry => PrototypeFixture.InterpretedOutcome(module, entry));
    Assert.That(expected, Is.EqualTo(new[] { result }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
