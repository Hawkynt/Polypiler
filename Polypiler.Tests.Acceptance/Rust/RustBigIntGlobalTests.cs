using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// <c>BigInt</c> constants and state at module level and lists of <c>BigInt</c> in Rust (#2502), built by <c>rustc</c>:
/// a computed constant made on first use, a global the function changes and restores, a store of an operation on the
/// element it replaces. They give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustBigIntGlobalTests {

  private const string Source = """
    const MASK64 = 0xFFFFFFFFFFFFFFFFn;
    const T1_FINAL = 1n << 63n;
    const BIG = (1n << 70n) - 3n;
    /** @type {BigInt} */
    let counter = 5n;
    /** @param {number} n @returns {number} */
    export function f(n) {
      counter = (counter * 3n + BigInt(n)) % MASK64;
      /** @type {BigInt[]} */
      const t = [T1_FINAL, 7n];
      t[1] &= ~T1_FINAL;
      t[0] ^= counter;
      /** @type {BigInt[]} */
      const l = [];
      l.push(counter);
      l.push(BIG);
      const result = Number((counter ^ T1_FINAL) & 0xFFFFn) + Number(BIG % 1000n) + Number(t[1]) + Number(l[1] % 7n) + Number(t[0] & 0xFFn);
      counter = 5n;
      return result;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task GlobalsOfBigInt_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("globals.mjs", Source).Module!;
    PrototypeCall[] calls = [new("f", [1.0]), new("f", [2.0]), new("f", [1000.0])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "466", "468", "1696" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
