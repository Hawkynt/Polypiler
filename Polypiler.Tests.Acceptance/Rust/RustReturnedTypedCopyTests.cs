using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A copy of a field's typed array a method gives back, written by the caller (#4086, hash/darkcrypt-md6.js and modes/siv.js),
/// built by <c>rustc</c>: the caller's copy changes, the field's array does not, as in node.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustReturnedTypedCopyTests {

  private const string Source = """
    class T {
      constructor() { /** @type {uint8[]} */ this.k = new Uint8Array(4); }
      /** @returns {uint8[]} */
      key() { return this.k; }
    }
    /** @returns {int32} */
    export function copied() { const t = new T(); const d = t.key(); const c = Array.from(d); c[0] = 9; return c[0] + t.k[0]; }
    /** @returns {int32} */
    export function sliced() { const t = new T(); const s = t.key().slice(0, 2); s[1] = 4; return s[1] + t.k[1]; }
    """;

  [Test]
  public async Task ACopyOfTheResultTheCallerWrites_LeavesTheFieldAsNodeDoes() {
    var module = JavaScriptFrontend.Import("typed.mjs", Source).Module!;
    PrototypeCall[] calls = [new("copied", []), new("sliced", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "9", "4" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
