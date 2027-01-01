using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Rows a loop over a list writes at the list's last use, built by <c>rustc</c> (#2863): modes/xts.js clears its tweaks with
/// <c>for (const tweak of tweaks) OpCodes.ClearArray(tweak)</c>. They give what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustForEachRowTests {

  private const string Source = """
    /** @param {uint8[]} a @returns {void} */
    function clear(a) { for (let i = 0; i < a.length; ++i) a[i] = 0; }
    /** @param {int32} n @returns {int32} */
    export function f(n) {
      /** @type {uint8[][]} */
      const rows = [];
      for (let i = 0; i < 3; ++i) rows.push(new Uint8Array([(n + i) & 255, i]));
      let s = 0;
      for (const row of rows) s += row[0] * 3 + row[1];
      for (const row of rows) clear(row);
      return s;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task RowsClearedAtTheListsLastUse_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("rows.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("f", [1]), new PrototypeCall("f", [254])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "21", "1530" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
