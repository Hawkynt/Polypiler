using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A name stored only for the message of an error and a parameter nothing reads, as the registration and the test
/// vectors of the Cipher framework have them (#2880), built by <c>rustc</c>: the crate is clean under clippy with
/// <c>-D warnings</c> and rustfmt, without an <c>#[allow]</c> of its own, and it gives and fails as the interpreter does.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustUnusedBindingTests {

  private const string Source = """
    class Alg { constructor() { this.name = null; this.size = 3; } }
    /** @param {int32} k @param {string} label @returns {int32} */
    function check(k, label) {
      if (k > 5) throw new Error(`bad ${k} in '${label}'`);
      return k * 2;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const a = new Alg();
      a.name = "x";
      if (k > a.size) throw new Error(`Algorithm '${a.name}' too large`);
      return check(k, a.name) + a.size;
    }
    """;

  [Test]
  public async Task UnreadBindings_LeaveACleanCrateThatRunsAsTheInterpreterDoes() {
    var imported = JavaScriptFrontend.Import("unused.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [1]), new PrototypeCall("run", [3]), new PrototypeCall("run", [4])];
    var expected = System.Array.ConvertAll(calls, call => FixtureCalls.Interpreted(module, call)!);
    Assert.That(expected, Is.EqualTo(new[] { "5", "9", "exception: Exception" }));
    // An exception nothing catches is a panic in Rust that carries its class.
    foreach (var checks in new[] { OverflowChecks.Panic, OverflowChecks.Wrap })
      Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(new[] { expected[0], expected[1], "panic: Exception" }), $"overflow checks {checks}");

    var files = RustCrates.Emit(module);
    Assert.That(RustCrates.Text(files, "src/lib.rs"), Does.Not.Contain("unused_variables"));
    var runner = RustRun.Runner(OverflowChecks.Panic);
    var package = RustCrates.Package(files);
    Assert.That(await runner.FormatCheckAsync(package), Is.Empty);
    Assert.That(await runner.ClippyAsync(package), Is.Empty);
  }

}
