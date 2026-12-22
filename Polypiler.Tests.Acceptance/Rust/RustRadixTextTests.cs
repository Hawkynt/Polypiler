using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// JavaScript's <c>toString(radix)</c> of an integer in Rust (#2456), built by <c>rustc</c>: a minus sign in
/// front of the digits of the magnitude, in the radixes 2, 16 and 36, for zero, the extremes of an <c>int32</c>
/// and values between - as the interpreter writes them.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustRadixTextTests {

  private const string Source = """
    /** @param {number} n @returns {string} */
    export function f(n) { const v = n | 0; return v.toString(2) + "/" + v.toString(16) + "/" + v.toString(36); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task RadixText_IsTheInterpretersText(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("radix.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [0.0]), new("f", [255.0]), new("f", [-255.0]), new("f", [2147483647.0]), new("f", [-2147483648.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected[2], Is.EqualTo("-11111111/-ff/-73"));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
