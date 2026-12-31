using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A method named <c>drop</c>, built by <c>rustc</c> (#4175): on a shared object, <c>h.drop()</c> would find <c>Rc</c>'s
/// destructor first (E0040), so it is called by its path; through a trait object it is the trait's; on a plain struct it
/// stays a method call. Each gives what the interpreter gives, which node gives too.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustDropMethodTests {

  private const string Shared = """
    class H {
      constructor() { /** @type {int32} */ this.n = 1; }
      drop() { this.n = 0; }
    }
    class W {
      constructor(h) { /** @type {H} */ this.h = h; }
    }
    /** @param {int32} n @returns {int32} */
    export function run(n) { const h = new H(); const w = new W(h); if (n > 1) w.h.drop(); return h.n; }
    """;

  private const string Virtual = """
    class B {
      constructor() { /** @type {int32} */ this.n = 1; }
      drop() { this.n = 0; }
    }
    class C extends B {
      drop() { this.n = 5; }
    }
    /** @param {B} h @param {int32} n @returns {int32} */
    function go(h, n) { if (n > 1) h.drop(); return h.n; }
    /** @param {int32} n @returns {int32} */
    export function run(n) { return go(new B(), n) * 10 + go(new C(), n); }
    """;

  private const string Plain = """
    class H {
      constructor() { /** @type {int32} */ this.n = 1; }
      drop() { this.n = 0; }
    }
    /** @param {int32} n @returns {int32} */
    export function run(n) { const h = new H(); if (n > 1) h.drop(); return h.n; }
    """;

  [TestCase(Shared, "0", "1", TestName = "AMethodNamedDrop_OfASharedObject_RunsTheMethod")]
  [TestCase(Virtual, "5", "11", TestName = "AMethodNamedDrop_ThroughATraitObject_RunsTheMethod")]
  [TestCase(Plain, "0", "1", TestName = "AMethodNamedDrop_OfAPlainStruct_RunsTheMethod")]
  public async Task AMethodNamedDrop_IsTheSourcesMethod(string source, string two, string one) {
    var imported = JavaScriptFrontend.Import("h.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("run", [2]), new("run", [1])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { two, one }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
