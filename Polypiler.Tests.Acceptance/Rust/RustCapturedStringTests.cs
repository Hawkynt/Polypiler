using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A string the function assigns and reads through <c>clean.charAt(i++)</c>, a closure the frontend makes and calls at
/// once, as encoding/base64.js decodes (#2901), built by <c>rustc</c>. It gives what the interpreter gives, which is what
/// node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustCapturedStringTests {

  private const string Source = """
    class B {
      /** @param {string} c @returns {int32} */
      charValue(c) { return c.charCodeAt(0) & 63; }
      /** @param {string} text @returns {int32} */
      decode(text) {
        /** @type {string} */
        let clean = text.replace(/[^A-Za-z0-9=]/g, "");
        let padding = 0;
        while (padding < clean.length && clean.charAt(clean.length - 1 - padding) === '=') padding++;
        clean = clean.substring(0, clean.length - padding);
        let i = 0;
        let sum = 0;
        while (i + 1 < clean.length) {
          const a = this.charValue(clean.charAt(i++));
          const b = this.charValue(clean.charAt(i++));
          sum = (sum * 7 + a * 64 + b) | 0;
        }
        return sum * 10 + padding;
      }
    }
    /** @param {string} text @returns {int32} */
    export function run(text) { return new B().decode(text); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AStringReadByAClosureCalledAtOnce_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("decode.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", ["QUJD"]), new PrototypeCall("run", [""]), new PrototypeCall("run", ["QQ=="]), new PrototypeCall("run", ["SGVsbG8sIFdvcmxkIQ=="])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "84070", "0", "11052", "-177683968" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
