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

  /// <summary>The object under another name reaches the method through its slot.</summary>
  [Test]
  public async Task TheObjectUnderAnotherName_RunsAsTheInterpreterDoes() {
    var source = Vectors.Replace("const i = this.CreateInstance(false);", "const own = this; const i = own.CreateInstance(false);", System.StringComparison.Ordinal);
    Assert.That(source, Is.Not.EqualTo(Vectors));
    PrototypeCall[] calls = [new("run", [1]), new("run", [2]), new("run", [5])];
    Assert.That(await RustRun.OutcomesAsync(JavaScriptFrontend.Import("alias.mjs", source).Module!, calls, OverflowChecks.Panic), Is.EqualTo(new[] { "8", "14", "50" }));
  }

  /// <summary>A class something derives from whose constructor runs a method, which reaches the one that hands the object on.</summary>
  /// <param name="body">The body of the method the constructor runs.</param>
  /// <param name="members">Further members of the class.</param>
  private static string FromTheConstructor(string body, string members = "") => $$"""
    class Inst {
      /** @param {Base} algorithm @param {int32} n */
      constructor(algorithm, n) { this.algorithm = algorithm; /** @type {int32} */ this.n = n; }
      /** @returns {int32} */
      result() { return this.n * 10 + this.algorithm.id(); }
    }
    class Base {
      constructor() { /** @type {int32} */ this.size = 2; /** @type {Inst|null} */ this.kept = null; /** @type {int32} */ this.expected = this.compute(); }
      /** @returns {int32} */
      id() { return 1 + this.size; }
      /** @param {int32} n @returns {Inst} */
      make(n) { return new Inst(this, n); }
      /** @returns {int32} */
      compute() { {{body}} }
      {{members}}
    }
    class Derived extends Base {
      constructor() { super(); this.size = 4; }
      /** @returns {int32} */
      id() { return 2 + this.size; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { /** @type {Base} */ let b = new Base(); if (k > 0) b = new Derived(); return b.expected; }
    """;

  /// <summary>The caller's own object, handed on in every way a method of the class can; the values are node's.</summary>
  [TestCase("return this.make(3).result();", "", "33", "34", TestName = "HandedOnDirectly_GivesNodesValues")]
  [TestCase("return this.through() + 1;", "/** @returns {int32} */ through() { return this.make(3).result(); }", "34", "35", TestName = "HandedOnThroughAnotherMethod_GivesNodesValues")]
  [TestCase("const g = () => this.make(3).result(); return g() + g();", "", "66", "68", TestName = "HandedOnInAClosure_GivesNodesValues")]
  [TestCase("this.kept = this.make(6); return this.kept.result();", "", "63", "64", TestName = "KeptInAFieldOfTheObject_GivesNodesValues")]
  [TestCase("return this.make(this.make(2).result()).result();", "", "233", "244", TestName = "HandedOnInAnArgument_GivesNodesValues")]
  public async Task AMethodTheConstructorRuns(string body, string members, string whole, string derived) {
    var module = JavaScriptFrontend.Import("own.mjs", FromTheConstructor(body, members)).Module!;
    PrototypeCall[] calls = [new("run", [0]), new("run", [1])];
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(new[] { whole, derived }));
  }

  /// <summary><c>super.make(n)</c> up three classes, each with its own <c>Rc</c>; the values are node's.</summary>
  [Test]
  public async Task AMethodCalledThroughSuperOverThreeClasses_GivesNodesValues() {
    var module = JavaScriptFrontend.Import("super.mjs", """
      class Inst {
        /** @param {Base} algorithm @param {int32} n */
        constructor(algorithm, n) { this.algorithm = algorithm; /** @type {int32} */ this.n = n; }
        /** @returns {int32} */
        result() { return this.n * 10 + this.algorithm.id(); }
      }
      class Base {
        constructor() { /** @type {int32} */ this.size = 0; }
        /** @returns {int32} */
        id() { return 1 + this.size; }
        /** @param {int32} n @returns {Inst} */
        make(n) { return new Inst(this, n); }
      }
      class Middle extends Base {
        constructor() { super(); this.size = 4; }
        /** @returns {int32} */
        id() { return 2 + this.size; }
        /** @param {int32} n @returns {Inst} */
        make(n) { return super.make((n + 1) | 0); }
      }
      class Last extends Middle {
        constructor() { super(); this.size = 9; }
        /** @param {int32} n @returns {Inst} */
        make(n) { return super.make((n * 2) | 0); }
      }
      /** @param {int32} k @returns {int32} */
      export function run(k) { /** @type {Base} */ let b = new Last(); if (k > 0) b = new Middle(); return b.make(k).result(); }
      """).Module!;
    PrototypeCall[] calls = [new("run", [-1]), new("run", [0]), new("run", [1]), new("run", [5])];
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(new[] { "1", "21", "26", "66" }));
  }

}
