using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// An element of a shared list a call gives, built by <c>rustc</c> (#4083, asymmetric/dilithium.js's <c>rejBoundedPoly</c>): the call
/// counts its runs and throws on the fourth, so a bounds check that ran it again would show in the count, as node gives it.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustListOnceTests {

  private const string Source = """
    class C {
      constructor() { this.n = 0; this.keep = []; }
      r() { this.n++; if (this.n > 3) throw new Error('twice'); const out = []; out.push(this.n); out.push(this.n * 7); this.keep = out; return this.n > 9 ? null : out; }
    }
    /** @returns {int32} */
    export function first() { const c = new C(); const d = c; const v = d.r()[0] === 1; return (v ? 100 : 0) + c.n; }
    /** @returns {int32} */
    export function last() { const c = new C(); const d = c; return d.r()[1] * 10 + c.n; }
    /** @returns {int32} */
    export function held() { const c = new C(); const d = c; const l = d.r(); return l[0] + l[1] + c.keep[1] + c.n; }
    """;

  [Test]
  public async Task AnElementOfAListACallGives_RunsTheCallOnce() {
    var module = JavaScriptFrontend.Import("once.mjs", Source).Module!;
    PrototypeCall[] calls = [new("first", []), new("last", []), new("held", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "101", "71", "16" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  private const string Changed = """
    using System.Collections.Generic;
    public sealed class C {
      public List<int> Keep = new List<int> { 1, 2 };
      public int N;
      public List<int> R() { N++; return Keep; }
    }
    public static class S {
      public static int Changed() { var c = new C(); c.R().Insert(1, 4); c.R()[1] = 7; c.R().RemoveAt(0); return c.Keep.Count * 100 + c.Keep[0] * 10 + c.N; }
    }
    """;

  /// <summary>An insert, a store and a removal through a call each run it once: [1, 2], [1, 4, 2], [1, 7, 2], [7, 2] and three calls.</summary>
  [Test]
  public async Task AChangeAtAPositionOfAListACallGives_RunsTheCallOnce() {
    var module = PrototypeFixture.Import("Changed.cs", Changed);
    PrototypeCall[] calls = [new("Changed", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "273" }), "what .NET gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
