using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Python;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The name and the class of a caught error of JavaScript in Rust and Python (#4717): one thrown in the try itself and one a
/// function throws, by its name, its text and <c>instanceof</c>. The expected values are node's.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
public sealed class RustErrorNameTests {

  private const string Source = """
    /** @param {number} k @returns {string} */
    export function here(k) { try { if (k > 1) throw new RangeError("r"); if (k > 0) throw new TypeError("t"); throw new Error("e"); } catch (e) { return e.name; } }
    /** @param {number} k @returns {string} */
    function pick(k) { if (k > 1) throw new RangeError("out"); if (k > 0) throw new TypeError(""); return "none"; }
    /** @param {number} k @returns {string} */
    export function called(k) { try { return pick(k); } catch (e) { return String(e) + "|" + `<${e}>` + "|" + (e instanceof RangeError ? "R" : "-"); } }
    """;

  private static readonly PrototypeCall[] _calls = [new("here", [0.0]), new("here", [1.0]), new("here", [2.0]), new("called", [0.0]), new("called", [1.0]), new("called", [2.0])];

  private static readonly string[] _node = ["Error", "TypeError", "RangeError", "none", "TypeError|<TypeError>|-", "RangeError: out|<RangeError: out>|R"];

  private static string[] Expected(Polypiler.Core.IR.IrModule module) {
    var interpreted = System.Array.ConvertAll(_calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(interpreted, Is.EqualTo(_node.Select(text => PrototypeFixture.Show(text))), "the interpreter");
    return interpreted;
  }

  [Test, Layer("rust")]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task Rust_NamesTheErrorAsNode() {
    var module = JavaScriptFrontend.Import("names.mjs", Source).Module!;
    Assert.That(await RustRun.OutcomesAsync(module, _calls, OverflowChecks.Panic), Is.EqualTo(Expected(module)));
  }

  [Test, Layer("pyperl")]
  [RequiresToolchain("python")]
  public async Task Python_NamesTheErrorAsNode() {
    var module = JavaScriptFrontend.Import("names.mjs", Source).Module!;
    var translated = PythonFixtures.Translate(module);
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    var outcomes = await PythonDriver.OutcomesAsync(translated.Source!, [.. _calls.Select(call => call with { Method = translated.Names![call.Method] })]);
    Assert.That(outcomes, Is.EqualTo(Expected(module)), translated.Source);
  }

}
