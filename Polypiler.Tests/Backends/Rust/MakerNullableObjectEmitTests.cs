using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A constructor that takes an object some caller gives null - a derived class's <c>super(null)</c> - and a maker whose callers
/// never do (block/baseking.js, whose framework instance constructor takes the algorithm): the maker passes <c>Some</c> of its
/// own object, which it takes as one that is never null.
/// </summary>
[TestFixture]
public sealed class MakerNullableObjectEmitTests {

  private const string Source = """
    class Algo { constructor() { this.size = 4; } }
    class Base {
      /** @param {Algo} algorithm */
      constructor(algorithm) { this.algorithm = algorithm; }
      /** @returns {int32} */
      size() { return this.algorithm === null ? -1 : this.algorithm.size; }
    }
    class Detached extends Base { constructor() { super(null); } }
    /** @returns {int32} */
    export function run() { return new Base(new Algo()).size() * 10 + new Detached().size(); }
    """;

  [Test]
  public void AMakerOfAnObjectNeverNull_PassesSomeOfIt() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("maker.mjs", Source).Module!));
    Assert.That(text, Does.Match(@"pub fn new\(algorithm: (&Rc<Algo>\) -> Rc<Self> \{\s+let this = Rc::new\(Self::default\(\)\);\s+\w+\(&\*?this, Some\(algorithm\.clone\(\)\)\);|Rc<Algo>\) -> Rc<Self> \{\s+let this = Rc::new\(Self::default\(\)\);\s+\w+\(&\*?this, Some\(algorithm\)\);)"));
  }

}
