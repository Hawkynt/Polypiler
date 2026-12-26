using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The test vectors of <c>permutation/simpira-v2.js</c> in Rust (#3167), built by <c>rustc</c>: the constructor of a class
/// something derives from calls a method that makes an instance of its algorithm, both given the maker's Rc. It gives
/// what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustSizedSelfTests {

  /// <summary>The test vectors of <c>permutation/simpira-v2.js</c> (#3167): a constructor of a class something derives from calls a method that makes an instance of its algorithm.</summary>
  private const string Vectors = """
    class Base {
      constructor() { /** @type {int32} */ this.size = 0; }
      /** @param {boolean} inverse @returns {Inst} */
      CreateInstance(inverse) { return null; }
    }
    class Inst {
      /** @param {Base} algorithm @param {boolean} inverse */
      constructor(algorithm, inverse) { this.algorithm = algorithm; /** @type {int32} */ this.n = algorithm.size + (inverse ? 1 : 0); }
      /** @returns {int32} */
      result() { return this.n * 2 + this.algorithm.size; }
    }
    class Alg extends Base {
      /** @param {int32} size */
      constructor(size) {
        super();
        this.size = size;
        /** @type {int32} */
        this.expected = this.compute();
      }
      /** @param {boolean} inverse @returns {Inst} */
      CreateInstance(inverse) { return new Inst(this, inverse); }
      /** @returns {int32} */
      compute() { /** @type {Inst} */ const i = this.CreateInstance(false); return i.result(); }
    }
    class Alg8 extends Alg {
      constructor() { super(8); }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { /** @type {Alg} */ let a = new Alg(k); if (k > 3) a = new Alg8(); return a.expected + a.CreateInstance(true).result(); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AConstructorThatMakesAnInstanceOfItsAlgorithm_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = JavaScriptFrontend.Import("vectors.mjs", Vectors).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [2]), new("run", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "8", "14", "50" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
