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
/// Global arrays used as a whole (#2668), built by <c>rustc</c>: a global the module initializer fills from another
/// global and later code copies whole (darkcrypt-cobra128576), a computed global handed to a function that reads it
/// (darkcrypt-dfc), and one of several globals named by a variable that a method reads into a field (fugue).
/// They give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustGlobalArrayWholeTests {

  private const string Cobra = """
    const STREAM = [3, 1, 4, 1, 5, 9, 2, 6];
    const LOW = STREAM.slice(0, 3);
    const HIGH = STREAM.slice(3, 8);
    const NONE = STREAM.slice(8, 8);
    function digest(a) { let s = 0; for (let i = 0; i < a.length; i++) s = (s * 31 + a[i]) % 1000003; return s; }
    export function copies(n) { const low = [...LOW]; const high = [...HIGH]; const none = [...NONE]; low[0] = n; return digest(low) * 7 + digest(high) + none.length + LOW[0]; }
    """;

  private const string Dfc = """
    const E = [11, 22, 33, 44, 55];
    const KD = [E[3], E[4]];
    const ONE = [E[0]];
    /** @param {number[]} a @param {number[]} b */
    function add(a, b) { let s = 0; for (let i = 0; i < b.length; i++) s += a[i] * 3 + b[i]; return s; }
    export function cp(y) { const x = [y, y + 1]; return add(x, KD) + add(x, ONE); }
    """;

  private const string Fugue = """
    const IV1 = new Uint32Array([1, 2, 3]);
    const IV2 = new Uint32Array([4, 5, 6, 7]);
    class F {
      constructor(v) { this.v = v; this.state = new Uint32Array(8); this.reset(); }
      reset() {
        let iv;
        if (this.v === 1) iv = IV1;
        else if (this.v === 2) iv = IV2;
        const zero = 8 - iv.length;
        for (let i = 0; i < 8; ++i) { if (i < zero) this.state[i] = 0; else this.state[i] = iv[i - zero]; }
      }
      sum() { let s = 0; for (let i = 0; i < 8; i++) s = (s * 31 + this.state[i]) % 1000003; return s; }
    }
    export function fugue(v) { return new F(v).sum(); }
    """;

  private static async Task Runs(string source, params PrototypeCall[] calls) {
    var imported = JavaScriptFrontend.Import("globals.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    var module = imported.Module!;
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  [Test]
  public Task AGlobalTheInitializerFills_CopiedWhole() => Runs(Cobra, new("copies", [5.0]), new("copies", [0.0]));

  [Test]
  public Task AComputedGlobal_HandedToAFunctionThatReadsIt() => Runs(Dfc, new("cp", [2.0]), new("cp", [10.0]));

  [Test]
  public Task GlobalsAVariableNames_ReadIntoAField() => Runs(Fugue, new("fugue", [1.0]), new("fugue", [2.0]));

}
