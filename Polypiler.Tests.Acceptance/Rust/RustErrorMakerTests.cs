using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A private function that only makes an exception, thrown where it is called (#3798, the group selection of
/// asymmetric/diffie-hellman.js), built by <c>rustc</c>: the throw is the throw of the construction, a call that selects a
/// group gives the interpreter's value and one that selects none fails where the interpreter throws.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustErrorMakerTests {

  private const string Source = """
    const NAMES = ['modp1', 'modp2'];
    /** @param {string} selector @returns {Error} */
    function unknownGroup(selector) { return new Error('Unknown group: ' + selector + '. Use one of ' + NAMES.join(', ')); }
    /** @param {string} s @returns {number} */
    function byName(s) { for (let i = 0; i < NAMES.length; i++) { if (NAMES[i] === s) return i + 1; } return 0; }
    /** @param {string} s @returns {number} */
    export function resolve(s) { const found = byName(s.trim()); if (found !== 0) { return found * 10; } throw unknownGroup(s); }
    /** @param {number} bits @returns {number} */
    export function bySize(bits) { if (bits === 1536) { return 1; } if (bits === 2048) { return 2; } throw unknownGroup('' + bits); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AGroupSelected_OrNone_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("groups.mjs", Source).Module!;
    PrototypeCall[] selected = [new("resolve", ["modp2"]), new("resolve", [" modp1 "]), new("bySize", [2048.0])];
    PrototypeCall[] none = [new("resolve", ["modp9"]), new("bySize", [1024.0])];
    var expected = System.Array.ConvertAll(selected, call => PrototypeFixture.InterpretedOutcome(module, call));
    // The interpreter throws the Error a crate panics with, named after its class (#1422).
    foreach (var call in none)
      Assert.Throws<IrException>(() => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(await RustRun.OutcomesAsync(module, [.. selected, .. none], checks),
      Is.EqualTo(expected.Concat(none.Select(_ => "panic: Exception"))));
  }

}
