using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A variable whose array a field of a plain struct takes, and a write through the variable or the field after that (#4730), built by
/// <c>rustc</c>: one array in node, and one in the crate, whose variable is the field from there on.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustPlainFieldVariableTests {

  private const string Source = """
    class Parts { /** @param {int32[]} a @param {int32[]} b */ constructor(a, b) { /** @type {int32[]} */ this.k1 = a; /** @type {int32[]} */ this.k2 = b; } }
    /** @param {int32[]} x @param {int32} v */
    function put(x, v) { x[1] = v; }
    /** @param {int32} n @returns {int32} */
    export function run(n) { const a = [1, 2]; const p = new Parts([5, 6], [3, 4]); BODY }
    """;

  // What node gives for run(50) and run(-3).
  [TestCase("p.k1 = a; a[1] = n; return p.k1[1] * 100 + p.k2[1];", "5004", "-296", TestName = "TheVariableIsWritten_RunsAsNodeDoes")]
  [TestCase("p.k1 = a; p.k1[1] = n; return a[1] * 100 + p.k2[1];", "5004", "-296", TestName = "TheFieldIsWritten_RunsAsNodeDoes")]
  [TestCase("p.k1 = a; put(a, n); return p.k1[1] * 100 + p.k2[1];", "5004", "-296", TestName = "AFunctionWritesTheVariable_RunsAsNodeDoes")]
  [TestCase("p.k1 = a; for (let i = 0; i < a.length; i++) a[i] = (a[i] + p.k1[(i + 1) % 2] * n) | 0; return p.k1[1] * 100 + p.k1[0];", "505301", "1695", TestName = "TheVariableAndTheFieldInOneLoop_RunsAsNodeDoes")]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task AVariableAPlainFieldTook(string body, params string[] node) {
    var module = JavaScriptFrontend.Import("parts.mjs", Source.Replace("BODY", body, System.StringComparison.Ordinal)).Module!;
    PrototypeCall[] calls = [new("run", [50]), new("run", [-3])];
    Assert.That(System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call)), Is.EqualTo(node), "the interpreter");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(node));
  }

}
