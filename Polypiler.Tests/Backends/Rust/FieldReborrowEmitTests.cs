using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// An operand the IR binds to a field's array because it reads it twice (#2478), in the shape of VMPC's keystream
/// step: where the function touches the field otherwise, the bound variable is the field, its cell borrowed where
/// each use stands.
/// </summary>
[TestFixture]
public sealed class FieldReborrowEmitTests {

  private const string Source = """
    const OpCodes = {
      /** @param {number} value @returns {uint8} */
      ToByte(value) { return value & 0xFF; }
    };
    class V {
      constructor() { /** @type {uint8[]} */ this.P = [3, 0, 2, 1]; /** @type {uint8} */ this.n = 0; /** @type {uint8} */ this.s = 0; }
      /** @returns {number} */
      step() {
        const pn = this.P[OpCodes.ToByte(this.n) & 3];
        this.s = this.P[OpCodes.ToByte(this.s + pn) & 3];
        const ps = this.P[OpCodes.ToByte(this.s) & 3];
        const z = this.P[OpCodes.ToByte(this.P[OpCodes.ToByte(ps) & 3] + 1) & 3];
        this.P[OpCodes.ToByte(this.n) & 3] = ps;
        this.P[OpCodes.ToByte(this.s) & 3] = pn;
        this.n = OpCodes.ToByte(this.n + 1) & 3;
        return z;
      }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const v = new V(); const w = v; let r = 0; for (let i = 0; i < k; ++i) r = r * 4 + (i % 2 == 0 ? v : w).step(); return r; }
    """;

  [Test]
  public void AnOperandBoundToAFieldThatIsTouchedOtherwise_IsTheField() {
    var module = JavaScriptFrontend.Import("vmpc.mjs", Source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("let pn: u8 = self.p.borrow()[(i32::from(to_byte(self.n.get() as f64)) & 3) as usize];"));
    Assert.That(text, Does.Contain("self.p.borrow()[t3 as usize] as f64"));
  }

  /// <summary>Shapes of RadioGatun, CTW and LZRLE (#2516): a field stored twice in one statement, an object given another before its field is named, a plain struct's field read by a call in an index.</summary>
  private const string Shapes = """
    class F {
      constructor() { /** @type {int32[]} */ this.counts = new Int32Array(4); /** @type {int32[]} */ this.n = new Int32Array(8); }
      /** @param {int32} c @param {int32} v */
      twice(c, v) { this.n[c] = this.n[c + 4] = v; }
    }
    class H {
      constructor() { /** @type {int32[]} */ this.prev = new Int32Array(8); }
      /** @param {int32} p @returns {int32} */
      at(p) { return p & (this.prev.length - 1); }
      /** @param {int32} p @returns {int32} */
      chain(p) { this.prev[this.at(p)] = p; return this.prev[this.at(p + 9)]; }
    }
    /** @param {F} a @param {F} b @param {int32} k @returns {int32} */
    function bump(a, b, k) {
      let f = a;
      if (k > 2) f = b;
      f.counts[k & 3] = f.counts[k & 3] + 1;
      return f.counts[k & 3];
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const a = new F(); const b = new F(); const h = new H();
      let r = 0;
      for (let i = 0; i < k; ++i) { r = r * 3 + bump(a, b, i) + h.chain(i); a.twice(i & 3, i + 1); }
      return r + a.n[0] + a.n[5] * 7 + b.counts[3] * 11;
    }
    """;

  [Test]
  public void AFieldStoredTwiceInOneStatement_IsTheFieldBothTimes() {
    var module = JavaScriptFrontend.Import("shapes.mjs", Shapes).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("self.n.borrow_mut()[index] = t3;"));
    Assert.That(text, Does.Contain("self.n.borrow_mut()[c as usize] = t4;"));
  }

  [Test]
  public void AnObjectGivenAnotherBeforeItsFieldIsNamed_IsReadWhereItStands() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("shapes.mjs", Shapes).Module!));
    Assert.That(text, Does.Contain("f.counts.borrow_mut()[t2 as usize] = t3;"));
  }

  [Test]
  public void APlainFieldACallReadsWhileItIsNamed_IsTheField() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("shapes.mjs", Shapes).Module!));
    Assert.That(text, Does.Not.Contain("let t1: &mut [i32] = &mut self.prev;"));
    Assert.That(text, Does.Contain("self.prev["));
  }

  /// <summary>The object given another while the field's variable lives: the variable would name the other object's field.</summary>
  [Test]
  public void AnObjectGivenAnotherWhileItsFieldIsNamed_IsRefused() {
    const string source = """
      class F { constructor() { /** @type {int32[]} */ this.c = new Int32Array(4); } }
      /** @param {F} a @param {F} b @returns {int32} */
      export function g(a, b) { let f = a; const s = f.c; f = b; s[0] = f.c[1] + 1; return s[0] + f.c[0]; }
      """;
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("given.mjs", source).Module!).Select(problem => problem.Message), Has.Some.Contain("touches the field otherwise"));
  }

}
