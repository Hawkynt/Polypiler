using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Fields of an arbitrary-precision integer (#2471): a <c>RefCell&lt;PlyBigInt&gt;</c>, zero until the constructor
/// sets it, read as a copy and written after its value is made; and the closure of a locked global named as a
/// keyword of the edition, whose parameter takes a trailing underscore.
/// </summary>
[TestFixture]
public sealed class BigIntFieldEmitTests {

  private const string Source = """
    const GEN = [3, 5, 7];
    class G {
      /** @param {number} seed */
      constructor(seed) { /** @type {bigint} */ this.state = BigInt(seed); }
      /** @returns {number} */
      next() { this.state = (this.state * 6364136223846793005n + 1n) & 0xFFFFFFFFFFFFFFFFn; return Number(this.state >> 33n); }
    }
    /** @param {number} s @returns {number} */
    export function f(s) { const g = new G(s); g.next(); GEN[1] = s; return g.next() + GEN[s % 3]; }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("gen.mjs", Source).Module!));

  [Test]
  public void AFieldOfABigInt_IsARefCellOfTheStruct() {
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("gen.mjs", Source).Module!), Is.Empty);
    Assert.That(Emitted(), Does.Contain("    pub state: RefCell<PlyBigInt>,"));
  }

  [Test]
  public void AFieldOfABigInt_IsWrittenAfterItsValueIsMade_AndBorrowedInPlace() {
    var text = Emitted();
    Assert.That(text, Does.Contain("let value = ply_big_of_f64(ply_js_integer(seed));\n        *self.state.borrow_mut() = value;"));
    Assert.That(text, Does.Contain("ply_big_to_f64(&ply_big_shift(&self.state.borrow(), -33))"));
  }

  [Test]
  public void TheClosureOfAGlobalNamedAsAKeyword_TakesATrailingUnderscore() {
    var text = Emitted();
    Assert.That(text, Does.Contain("ply_with(&GEN, |gen_| gen_[1] = s);"));
    Assert.That(text, Does.Not.Contain("|gen|"));
  }

}
