using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Tables filled row by row through a local list of fields while a method the loop calls reads them, as Blowfish and
/// bcrypt fill their S-boxes (#2891), built by <c>rustc</c>: one copy of the loop per field, each row the field itself.
/// It gives what the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldListLoopTests {

  private const string Source = """
    class Box {
      constructor() { this.s1 = [1, 2, 3, 4]; this.s2 = [5, 6, 7, 8]; this.s3 = [0, 0, 0, 0]; }
      /** @param {int32} x @returns {int32} */
      mix(x) { return (x + this.s1[x & 3] + this.s2[(x >> 2) & 3]) | 0; }
      init() {
        let v = 1;
        const boxes = [this.s1, this.s2, this.s3];
        for (let n = 0; n < boxes.length; n++) {
          const s = boxes[n];
          for (let i = 0; i < 4; i++) { v = this.mix(v + n); s[i] = v; }
        }
      }
    }
    /** @returns {int32} */
    export function first() { const b = new Box(); b.init(); return b.s1[3]; }
    /** @returns {int32} */
    export function second() { const b = new Box(); b.init(); return b.s2[0] - b.s2[3]; }
    /** @returns {int32} */
    export function third() { const b = new Box(); b.init(); return b.s3[1] + b.s3[2]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task TablesFilledThroughAListOfFields_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("boxes.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("first", []), new PrototypeCall("second", []), new PrototypeCall("third", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "61", "-176", "1358" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
