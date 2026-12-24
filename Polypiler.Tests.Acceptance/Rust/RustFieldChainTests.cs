using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The typed array of an object a field holds, <c>this.perm.words</c>, written through the variable each store binds
/// while a method of that object runs, as aead/gimli24.js keeps its state (#2900), built by <c>rustc</c>. It gives what
/// the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldChainTests {

  private const string Source = """
    class Perm {
      constructor() { this.words = new Uint32Array(4); for (let i = 0; i < 4; i++) this.words[i] = i + 1; }
      permute() { for (let i = 0; i < 4; i++) this.words[i] = (this.words[i] * 3 + i) >>> 0; }
    }
    class Inst {
      constructor() { this.perm = new Perm(); }
      /** @param {int32} n */
      absorb(n) {
        const w = n & 3;
        this.perm.words[w] = (this.perm.words[w] ^ 0x01) >>> 0;
        this.perm.words[3] = (this.perm.words[3] ^ 0x01000000) >>> 0;
        this.perm.permute();
      }
    }
    /** @param {int32} k @returns {number} */
    export function run(k) { const a = new Inst(); for (let i = 0; i < k; i++) a.absorb(i * 5); return a.perm.words[0] + a.perm.words[3]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AnArrayOfAHeldObject_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("chain.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [0]), new PrototypeCall("run", [1]), new PrototypeCall("run", [7])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "5", "50331663", "1761619653" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
