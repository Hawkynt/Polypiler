using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The Array a property gives that sibling classes declare, read and written through their base in Rust (#3556), built by
/// <c>rustc</c>: its length, an element, a store, a step, a growth and a reader it is lent to. The values are node's.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustChosenArrayTests {

  private const string Source = """
    class Base { constructor() { this.name = "b"; } }
    class A extends Base { constructor() { super(); this.k = [1]; } }
    class B extends Base { constructor() { super(); this.k = [2, 3]; } }
    class C extends Base { constructor() { super(); this.k = [4, 5, 6]; } }
    /** @param {float64[]} x */
    function first(x) { return x[0]; }
    /** @param {Base} b @returns {int32} */
    function g(b) {
      const before = b.k.length;
      b.k[0] = 2.5;
      b.k[0]++;
      b.k.push(7);
      return ((before * 1000 + b.k.length * 100 + b.k[b.k.length - 1] * 10 + first(b.k)) * 2) | 0;
    }
    /** @param {int32} n @returns {int32} */
    export function run(n) { if (n > 1) return g(new C()); if (n > 0) return g(new B()); return g(new A()); }
    """;

  [Test]
  public async Task TheArrayOfASibling_IsReadAndWrittenAsInJavaScript() {
    var module = JavaScriptFrontend.Import("chosen.mjs", Source).Module!;
    PrototypeCall[] calls = [new("run", [0]), new("run", [1]), new("run", [2])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "2547", "4747", "6947" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
