using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A maker whose callers never give null, of a constructor a derived class's <c>super(null)</c> may (block/baseking.js),
/// built by <c>rustc</c> (#2867). It gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustMakerNullableObjectTests {

  private const string Source = """
    class Algo { constructor() { this.size = 4; } }
    class Base {
      /** @param {Algo} algorithm */
      constructor(algorithm) { this.algorithm = algorithm; }
      /** @returns {int32} */
      size() { return this.algorithm === null ? -1 : this.algorithm.size; }
    }
    class Detached extends Base { constructor() { super(null); } }
    /** @returns {int32} */
    export function run() { return new Base(new Algo()).size() * 10 + new Detached().size(); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AMakerOfAnObjectNeverNull_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("maker.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "39" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
