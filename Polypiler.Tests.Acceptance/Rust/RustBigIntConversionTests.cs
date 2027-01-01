using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A number cut to 64 bits through a big integer, <c>BigInt.asUintN(64, BigInt(x))</c>, in a module that has no
/// other big integer (OpCodes.Unpack64BE of mac/gmac.js), built by <c>rustc</c> (#2882). The crate carries the
/// helper of the type's order, and gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustBigIntConversionTests {

  private const string Source = """
    /**
     * @param {number} qword
     * @returns {int32}
     */
    export function high(qword) {
      const value = BigInt.asUintN(64, BigInt(qword));
      return Number(value >> 32n);
    }
    /**
     * @param {number} qword
     * @returns {int32}
     */
    export function low(qword) {
      const value = BigInt.asUintN(64, BigInt(qword));
      return Number(value & 0xFFFFn);
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ANumberCutThroughABigInteger_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("unpack.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [
      new PrototypeCall("high", [4294967296.0 * 5 + 7]),
      new PrototypeCall("low", [4294967296.0 * 5 + 0x12345]),
      new PrototypeCall("high", [0.0]),
      new PrototypeCall("low", [-1.0]),
    ];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "5", "9029", "0", "65535" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
