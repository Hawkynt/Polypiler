using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Maps of objects (#3188) and positions of views read only sometimes (#3170), built by <c>rustc</c>: each gives what the
/// interpreter gives - a map given an object of a variable that may be null, one that holds null, and loops over the values.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustMapOfObjectsTests {

  private const string Pair = "class P { /** @param {int32} n */ constructor(n) { /** @type {int32} */ this.n = n; /** @type {int32} */ this.c = 0; } }\n";

  [TestCase("const m = new Map(); let p = m.get(x); if (!p) { p = new P(x); m.set(x, p); } p.c++; const q = m.get(x); return (q ? q.c : 7) * 10 + m.size;", TestName = "AnObjectOfAVariableThatMayBeNull_IsKept")]
  [TestCase("const m = new Map(); m.set(1, new P(5)); m.set(2, null); const p = m.get(x); return p ? p.n : m.has(x) ? -2 : -1;", TestName = "AMapThatHoldsNull_GivesItBack")]
  [TestCase("const m = new Map(); m.set(1, new P(5)); m.set(2, null); let s = 0; for (const v of m.values()) s = s * 10 + (v ? v.n : 3); return s + x;", TestName = "ALoopOverAMapThatHoldsNull_SeesIt")]
  [TestCase("const m = new Map(); m.set(1, new P(5)); m.set(2, new P(x)); let s = 0; for (const [k, v] of m) { s = s * 10 + v.n + k; v.n = 1; } for (const v of m.values()) s += v.n; return s;", TestName = "ALoopOverAMap_WritesTheObjectsItHolds")]
  public async Task Map(string body)
    => await SameAsync(Pair + "/** @param {int32} x @returns {int32} */\nexport function f(x) { " + body + " }");

  [Test]
  public async Task APositionReadOnlyWhereItLies_DoesNotTrap() => await SameAsync("""
    class Box {
      constructor() { /** @type {uint8[]} */ this.b = new Uint8Array([1, 2, 0, 1]); }
      /** @param {int32} i @returns {int32} */
      part(i) { const r = i < this.b.length ? this.b.slice(this.b[i], 4) : new Uint8Array(1); return r.length; }
    }
    /** @param {int32} x @returns {int32} */
    export function f(x) { return new Box().part(x); }
    """);

  private static async Task SameAsync(string source) {
    var module = JavaScriptFrontend.Import("same.mjs", source).Module!;
    PrototypeCall[] calls = [new("f", [1]), new("f", [2]), new("f", [4])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
