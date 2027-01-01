using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The constructs of asymmetric/hawk.js clippy and rustfmt wanted otherwise (#4092), built by <c>rustc</c>: a mask with every
/// bit of its width, an element or a variable on the right of an operator that commutes, a whole copy only lent, short
/// arguments and a vector or a choice in nested calls. They give what node and the interpreter give, and the crates pass
/// <c>cargo clippy -- -D warnings</c> and <c>cargo fmt --check</c>.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustHawkLintTests {

  private const string Copies = """
    class Box {
      constructor() { /** @type {int32} */ this.n = 0; }
      /** @param {uint8[]} data */
      feed(data) { for (let i = 0; i < data.length; ++i) this.n = (this.n + data[i]) | 0; }
      /** @param {uint8[]} data */
      scrub(data) { data[0] = 0; this.n = (this.n + data.length) | 0; }
      /** @param {uint8[]} data @param {uint8[]} into */
      both(data, into) { into[0] = 7; this.n = (this.n + data[0]) | 0; }
    }
    /** @param {uint8[]} key @returns {int32} */
    function lentKey(key) {
      const b = new Box();
      b.feed(Array.from(key));
      /** @type {uint8[]} */
      const own = [1, 2, 3];
      own[0] = key.length;
      b.feed(Array.from(own));
      return b.n;
    }
    /** @param {uint8[]} key @returns {int32} */
    function writtenKey(key) {
      const b = new Box();
      b.scrub(Array.from(key));
      return b.n + key[0];
    }
    /** @param {uint8[]} key @returns {int32} */
    function namedKey(key) {
      const b = new Box();
      const out = [1, 2];
      b.both(Array.from(out), out);
      return b.n + out[0] + key.length;
    }
    /** @param {int32} n @returns {int32} */
    export function lent(n) { /** @type {uint8[]} */ const key = [5, 6]; key[0] = n; return lentKey(key); }
    /** @param {int32} n @returns {int32} */
    export function written(n) { /** @type {uint8[]} */ const key = [5, 6]; key[0] = n; return writtenKey(key); }
    /** @param {int32} n @returns {int32} */
    export function named(n) { /** @type {uint8[]} */ const key = [5, 6]; key[0] = n; return namedKey(key); }
    """;

  private const string Shapes = """
    public static class Hawk {
      static ulong Long(ulong x) => x & 0xFFFFFFFFFFFFFFFFUL;
      static uint Word(uint x) => x & 0xFFFFFFFFu;
      static int Signed(int x) => -1 & x;
      static uint Narrow(uint x) => x & 0x7FFFFFFFu;
      static double Element(double[] lo, double a, double b) { lo[0] = a + b + lo[0]; lo[1] = a * lo[1]; return lo[0] + lo[1]; }
      static double Local(double x, double a) { x = a + x; return x; }
      static int Init(int name, int logn, int pk_size, int sig_size, int salt_len, int max_norm, int l2low, int d0high, int bits, int lows)
        => name + logn + pk_size + sig_size + salt_len + max_norm + l2low + d0high + bits + lows;
      public static double F(int n) {
        var lo = new double[] { 0.25, 3.0 };
        var e = Element(lo, n, 0.5);
        var name = n; var logn = n + 1; var pk_size = n + 2; var sig_size = n + 3; var salt_len = n + 4;
        var max_norm = n + 5; var l2low = n + 6; var d0high = n + 7; var bits = n + 8; var lows = n + 9;
        var sum = Init(name, logn, pk_size, sig_size, salt_len, max_norm, l2low, d0high, bits, lows);
        return e + Local(n, 1.5) + Long((ulong)n) + Word((uint)n) + Signed(n) + Narrow(0xFFFFFFFFu - (uint)n) + sum;
      }
    }
    """;

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task AWholeCopyOnlyLent_GivesWhatNodeGives_AndPassesClippyAndFmt() {
    var module = JavaScriptFrontend.Import("copies.mjs", Copies).Module!;
    PrototypeCall[] calls = [new("lent", [5]), new("written", [5]), new("named", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "18", "7", "10" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
    await Clean(module);
  }

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task MasksCompoundsAndShortArguments_GiveWhatTheInterpreterGives_AndPassClippyAndFmt() {
    var module = PrototypeFixture.Import("hawk.cs", Shapes);
    PrototypeCall[] calls = [new("F", [2]), new("F", [-7])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
    await Clean(module);
  }

  private static async Task Clean(Polypiler.Core.IR.IrModule module) {
    var runner = RustRun.Runner(OverflowChecks.Panic);
    var package = RustCrates.Package(RustCrates.Emit(module));
    Assert.That(await runner.ClippyAsync(package), Is.Empty);
    Assert.That(await runner.FormatCheckAsync(package), Is.Empty);
  }

}
