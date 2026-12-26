using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// BigInt arrays handed to a helper that writes them in place and read again afterwards, as
/// <c>hash/dstu7564.js</c> keeps its state (#2630), built by <c>rustc</c>: held by a field and by a local,
/// handed once and twice in one call. They give what the interpreter gives, where the crate failed to build
/// with E0382 on an <c>Rc</c> moved and then used.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustBigIntArrayHandOffTests {

  private const string Source = """
    /** @param {uint64[]} s @param {uint64[]} t */
    function mix(s, t) { for (let i = 0; i < s.length; i++) s[i] = (s[i] * 3n + t[(i + 1) % t.length]) & 0xffffffffffffffffn; }
    /** @param {uint64[]} s */
    function fold(s) { let x = 0n; for (let i = 0; i < s.length; i++) x ^= s[i]; return Number(x & 0xffffn); }
    class Hash {
      constructor() { this.state = [1n, 2n, 3n, 0xfedcba9876543210n]; this.other = [9n, 8n, 7n, 6n]; }
      run(n) { for (let r = 0; r < n; r++) { mix(this.state, this.other); mix(this.other, this.other); } return fold(this.state) ^ fold(this.other); }
    }
    export function field(n) { return new Hash().run(n); }
    export function local(n) { const s = [5n, 6n, 7n, 8n]; const t = [1n, 1n, 2n, 3n]; for (let r = 0; r < n; r++) { mix(s, t); mix(s, s); } return fold(s) ^ fold(t); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ArraysHandedToAWritingHelper_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("handoff.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("field", [0.0]), new("field", [1.0]), new("field", [5.0]), new("local", [0.0]), new("local", [3.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
