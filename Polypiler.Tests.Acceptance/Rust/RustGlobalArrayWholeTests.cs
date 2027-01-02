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

  // whipPositions of asymmetric/mayo.js (#4830): a table by its number, or null, read by its caller and by what that hands it to.
  private const string Mayo = """
    const WHIP_2 = [1, 1, 0, 0, 1, 0];
    const WHIP_3 = [2, 1, 0, 2];
    /** @param {int32} k @returns {int32[]|null} */
    function whip(k) { switch (k) { case 2: return WHIP_2; case 3: return WHIP_3; default: return null; } }
    /** @param {int32[]} t @returns {int32} */
    function last(t) { return t[t.length - 1]; }
    /** @param {int32} k @returns {int32} */
    export function label(k) { const t = whip(k); if (!t) return -1; let s = last(t); for (let i = 0; i < t.length; ++i) s = s * 3 + t[i]; return s; }
    """;

  // BuildFieldTables and RainbowField of asymmetric/rainbow.js (#4830): tables a function fills when the module loads, one from the
  // other and from its own elements, and read while it fills them; each object keeps one of them.
  private const string Rainbow = """
    const SMALL = new Uint8Array(4);
    const LARGE = new Uint8Array(8);
    class Field {
      /** @param {int32} size */
      constructor(size) { /** @type {Uint8Array} */ this.inv = size === 4 ? SMALL : LARGE; }
      /** @param {int32} i @returns {int32} */
      at(i) { return this.inv[i]; }
    }
    /** @param {int32} i */
    function large(i) { LARGE[i] = SMALL[i & 3] + LARGE[i - 1]; }
    function build() { for (let i = 0; i < 4; ++i) SMALL[i] = i * 3 + 1; for (let i = 1; i < 8; ++i) { large(i); if (LARGE[i] === 200) break; } }
    const EARLY = LARGE[3] + 1;
    build();
    const LATE = new Field(8).at(3);
    /** @param {int32} size @param {int32} i @returns {int32} */
    export function field(size, i) { return new Field(size).at(i) * 1000 + EARLY * 100 + LATE; }
    """;

  // A list of two variables' arrays whose row is taken off and read, accepted since the variables of two functions are told apart (#4830).
  private const string Popped = """
    /** @param {uint32[]} x @param {uint32[]} y @returns {uint32[]} */
    function xor64(x, y) {
      /** @type {uint32[]} */
      const w = [(x[0] ^ y[0]) >>> 0, (x[1] ^ y[1]) >>> 0];
      return w;
    }
    /** @param {int32} k @returns {uint32[][][]} */
    function keysOf(k) {
      /** @type {uint32[][][]} */
      const keys = new Array(4);
      /** @type {uint32[]} */
      let left = [k, 1];
      /** @type {uint32[]} */
      let right = [2, k];
      for (let r = 0; r < 4; r++) {
        left = xor64(right, left);
        const t = left; left = right; right = t;
        /** @type {uint32[][]} */
        const pair = [left, right];
        keys[r] = pair;
      }
      return keys;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const keys = keysOf(k);
      let s = 0;
      for (let r = 0; r < 4; r++) { const last = keys[r].pop(); s = s * 3 + last[0] + keys[r][0][1]; }
      return s;
    }
    """;

  /// <summary>What node gives for the shapes of #4830.</summary>
  [TestCase(Mayo, "label", new[] { 2, 3, 5 }, new[] { "327", "227", "-1" }, TestName = "ATableAFunctionReturns_RunsAsNodeDoes")]
  [TestCase(Rainbow, "field", new[] { 4, 2, 8, 7 }, new[] { "7121", "43121" }, TestName = "TablesAFunctionFillsAtTheStart_RunAsNodeDoes")]
  [TestCase(Popped, "run", new[] { 3, 8 }, new[] { "166", "666" }, TestName = "ARowTakenOffAListOfVariables_RunsAsNodeDoes")]
  public async Task TablesCompleteOnceTheModuleHasLoaded(string source, string function, int[] arguments, string[] node) {
    var module = JavaScriptFrontend.Import("globals.mjs", source).Module!;
    var calls = arguments.Chunk(arguments.Length / node.Length).Select(chunk => new PrototypeCall(function, [.. chunk.Cast<object>()])).ToArray();
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(node));
  }

}
