using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// What the Cipher framework of the corpus needs of the Rust backend (#2442), on JavaScript of its
/// shape: a property of a class hierarchy whose getter and setter share a name, the array a getter
/// gives back from a field, a test for null of what a virtual method gives, an array parameter that
/// may be null and is written, a list made in a call's arguments and JavaScript's <c>indexOf</c>.
/// </summary>
[TestFixture]
public sealed class CipherFrameworkEmitTests {

  private const string Hierarchy = """
    class Base {
      constructor() { /** @type {number[]|null} */ this._key = null; this.rounds = 0; }
      /** @returns {number[]|null} */
      get key() { return this._key; }
      /** @param {number[]|null} v */
      set key(v) { this._key = v; }
      /** @returns {number[]} */
      block() { return [1]; }
    }
    class Derived extends Base {
      /** @param {number[]|null} v */
      set key(v) { if (v === null) { this._key = null; return; } this._key = [...v]; this.rounds = v.length; }
      /** @returns {number[]|null} */
      get key() { return this._key; }
      /** @returns {number[]} */
      block() { return [2, 3]; }
    }
    /** @param {number[]|null} a */
    function clear(a) { if (!a) return; for (let i = 0; i < a.length; ++i) a[i] = 0; }
    /** @param {number[][]} arrays @returns {number} */
    function count(arrays) { let n = 0; for (let i = 0; i < arrays.length; ++i) { const arr = arrays[i]; n += arr.length; } return n; }

    """;

  private const string Body = """
    /** @param {number} x @returns {number} */
    export function f(x) {
      const d = new Derived();
      const b = /** @type {Base} */ (d);
      if (b.key === null) b.key = [x, 2, 3];
      const k = b.key;
      const blk = b.block();
      clear(d._key);
      clear(null);
      const z = [0.5, 1.5];
      clear(z);
      const list = [5, 6, 7];
      return k.length + blk.length + count([[1], [2, 3]]) + list.indexOf(x) + d.rounds + z[0];
    }
    """;

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("framework.mjs", source).Module!));

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("framework.mjs", source).Module!).Select(problem => $"{problem.Code} {problem.Message}")];

  /// <summary>Happy path: the getter keeps the property's name in the trait, the setter is <c>set_</c> it.</summary>
  [Test]
  public void PropertyOfATrait_HasItsGetterAndItsSetter() {
    var text = Emitted(Hierarchy + Body);
    Assert.That(text, Does.Contain("fn key(&self) -> Option<Vec<f64>> {"));
    Assert.That(text, Does.Contain("fn set_key(&self, v: Option<&[f64]>) {"));
    Assert.That(text, Does.Contain("Base::set_key(&*b, Some(&[x, 2.0f64, 3.0f64]));"));
  }

  /// <summary>Equivalence classes: a test for null of a virtual getter, a local given what it gives, a virtual method's array.</summary>
  [Test]
  public void ResultOfAVirtualMethod_IsTestedForNull_AndHeld() {
    var text = Emitted(Hierarchy + Body);
    Assert.That(text, Does.Contain("Base::key(&*b).is_none()"));
    Assert.That(text, Does.Contain("let k: Option<Vec<f64>> = Base::key(&*b);"));
    Assert.That(text, Does.Contain("let blk: Vec<i32> = Base::block(&*b);"));
  }

  /// <summary>Happy path and boundaries: an array parameter that may be null and is written, passed null, a field that may be null and a vector.</summary>
  [Test]
  public void NullableArrayParameter_ThatIsWritten_IsAnOptionOfAnExclusiveBorrow() {
    var text = Emitted(Hierarchy + Body);
    Assert.That(text, Does.Contain("fn clear(a: Option<&mut [f64]>) {\n    let mut a = a;"));
    Assert.That(text, Does.Contain("ply_non_null_mut(&mut a)[i as usize] = 0.0;"));
    Assert.That(text, Does.Contain("clear(d.key.borrow_mut().as_deref_mut());"));
    Assert.That(text, Does.Contain("clear(None);"));
    Assert.That(text, Does.Contain("clear(Some(&mut z));"));
  }

  /// <summary>Equivalence classes: a list made in the arguments is borrowed as an array; an element of a list held as a whole is a copy; indexOf.</summary>
  [Test]
  public void ListMadeInTheArguments_IsBorrowed_AndIndexOfCompares() {
    var text = Emitted(Hierarchy + Body);
    Assert.That(text, Does.Contain("count(&[vec![1.0], vec![2.0, 3.0]])"));
    Assert.That(text, Does.Contain(".position(|element| element == &"));
  }

  /// <summary>Exception path: a copy of a field's array that the caller writes would part from the field, which the source shares.</summary>
  [Test]
  public void CopyOfAFieldsArray_ThatIsWritten_IsRefused() {
    var source = Hierarchy + """
      /** @returns {number} */
      export function f() {
        const d = new Derived();
        d.key = [1, 2];
        const k = /** @type {number[]} */ (d.key);
        k[0] = 5;
        return k[0];
      }
      """;
    Assert.That(Problems(source), Has.Some.Contains("the variable 'k' given a field's array or another one, and written"));
  }

}
