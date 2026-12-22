using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Lists that may be null (#2448): a collection type the module gives null or tests for it is the
/// <c>Option</c> of the shared list everywhere, used through <c>ply_non_null</c>; and the fields of a
/// struct whose names meet in snake case are told apart.
/// </summary>
[TestFixture]
public sealed class NullableCollectionEmitTests {

  /// <summary>A list field that starts null beside a base class's field of the same name without its underscore, and two fields that are one name in snake case.</summary>
  internal const string Source = """
    class Base {
      constructor() { this.tagSize = 0; /** @type {number[]} */ this.aad = []; }
    }
    class Holder extends Base {
      constructor() { super(); /** @type {number[]|null} */ this._aad = null; this.TAG_SIZE = 16; }
      /** @param {number} x */
      add(x) { if (this._aad === null) this._aad = []; this._aad.push(x); }
      /** @returns {number} */
      size() { return this._aad !== null ? this._aad.length : -1; }
    }
    /** @param {boolean} fill @returns {number} */
    export function f(fill) {
      const h = new Holder();
      if (fill) { h.add(3); h.add(4); }
      let total = 0;
      if (h._aad !== null) for (const v of h._aad) total += v;
      return h.size() * 100 + total + h.TAG_SIZE + h.tagSize + h.aad.length;
    }
    /** @returns {number} */
    export function g() { const h = new Holder(); return h._aad.length; }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("nullable.mjs", Source).Module!));

  /// <summary>Happy path and equivalence classes: null, a new list, a test both ways, a change, a loop and a read through the Option.</summary>
  [Test]
  public void ListThatMayBeNull_IsTheOptionOfTheSharedList() {
    var text = Emitted();
    Assert.That(text, Does.Contain("_aad: RefCell<Option<Rc<RefCell<Vec<f64>>>>>,"));
    Assert.That(text, Does.Contain("*this._aad.borrow_mut() = None;"));
    Assert.That(text, Does.Contain("if this._aad.borrow().clone().is_none() {\n        *this._aad.borrow_mut() = Some(Rc::new(RefCell::new(Vec::new())));"));
    Assert.That(text, Does.Contain("ply_non_null(&t0).borrow_mut().push(x);"));
    Assert.That(text, Does.Contain("this._aad.borrow().clone().is_some()"));
    Assert.That(text, Does.Contain("for entry in ply_non_null(&t2).borrow().iter() {"));
  }

  /// <summary>Boundaries: a field beside one of its name without the underscore keeps it; two names that are one in snake case take the class's name.</summary>
  [Test]
  public void FieldsWhoseNamesMeet_AreToldApart() {
    var text = Emitted();
    Assert.That(text, Does.Contain("    pub tag_size: Cell<i32>,\n    pub aad: RefCell<Vec<f64>>,\n    pub _aad: RefCell<Option<Rc<RefCell<Vec<f64>>>>>,\n    pub tag_size_holder: Cell<i32>,"));
  }


  /// <summary>The public reader of a module's list that may be null (#2467): the copy of its elements in an <c>Option</c>.</summary>
  [Test]
  public void AGlobalListThatMayBeNull_IsReadAsTheOptionOfACopy() {
    const string global = """
      /** @type {number[]|null} */
      let table = null;
      /** @returns {number} */
      export function f() { if (table === null) table = [1, 2]; table.push(3); return table.length; }
      """;
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("table.mjs", global).Module!)),
      Does.Contain("pub fn table() -> Option<Vec<i32>> {\n    TABLE.with(|table| table.borrow().as_ref().map(|list| list.borrow().clone()))\n}"));
  }

}
