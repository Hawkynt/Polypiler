using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A variable whose array the function gives to a field, <c>this.Lr = Lr;</c>, then writes (#2484): read as the field
/// from there to its last use, so that the writes reach the array the field holds, as .NET shares it; where the field is
/// given another array first, the variable keeps its own.
/// </summary>
[TestFixture]
public sealed class FieldGivenEmitTests {

  private const string Source = """
    class H {
      constructor() { /** @type {uint8[]|null} */ this.lr = null; }
      /** @param {number} n @returns {number} */
      init(n) { /** @type {uint8[]} */ const lr = new Array(4); this.lr = lr; for (let i = 0; i < 4; i++) lr[i] = n + i; return this.lr[3]; }
      /** @param {number} n @returns {number} */
      swap(n) { /** @type {uint8[]} */ const lr = new Array(4); this.lr = lr; this.lr = new Array(4); lr[0] = n; return lr[0] + this.lr[0]; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const h = new H(); const g = h; return g.init(n) + h.lr[1]; }
    /** @param {number} n @returns {number} */
    export function s(n) { const h = new H(); const g = h; return g.swap(n) + h.lr.length; }
    """;

  [Test]
  public void AVariableGivenToAField_IsTheFieldAfterwards() {
    var module = JavaScriptFrontend.Import("given.mjs", Source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("*self.lr.borrow_mut() = Some(lr);\n        for i in 0i32..4 {"));
    Assert.That(text, Does.Contain("self.lr.borrow_mut().as_mut().expect(\"NullReference\")[i as usize] = value;"));
    Assert.That(text, Does.Contain("*self.lr.borrow_mut() = Some(lr.clone());\n        *self.lr.borrow_mut() = Some(vec![0.0; 4]);\n        lr[0] = n;"), "a field given another array parts from the variable");
  }

}
