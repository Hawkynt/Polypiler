using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A character taken with a step, <c>r += s.charAt(k++)</c> of classical/bazeries.js (#2813), which the frontend makes a closure
/// called at once, built by <c>rustc</c>: appended, assigned and handed to a function, past the end and at the last character.
/// It gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustInvokedClosureTests {

  private const string Source = """
    /** @param {string} t @returns {int32} */
    function size(t) { return t.length; }
    /** @param {string} s @returns {string} */
    export function take(s) { let r = ''; let k = 0; for (let i = 0; i < 3; i++) { if (k < s.length) r += s.charAt(k++); } return r + k; }
    /** @param {string} s @returns {string} */
    export function moved(s) { let k = 0; let c = s.charAt(k++); c = c + s.charAt(k++); return c + size(s.charAt(k++)) + k; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ACharacterTakenWithAStep_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("taken.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new("take", ["ab"]), new("take", [""]), new("take", ["abcd"]), new("moved", ["xy"]), new("moved", ["xyz"])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "ab2", "0", "abc3", "xy03", "xy13" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
