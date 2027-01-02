using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Arrays of strings whose elements may be null (#3317): an array the module stores null in, or tests an element of for
/// it, is a <c>Vec&lt;Option&lt;Vec&lt;u16&gt;&gt;&gt;</c>, its strings stored as <c>Some(..)</c>, its null as <c>None</c>,
/// its elements tested in place and read through <c>ply_non_null</c>.
/// </summary>
[TestFixture]
public sealed class NullableStringElementEmitTests {

  internal const string Source = """
    class Table {
      constructor() {
        /** @type {string[]} */
        this.keys = new Array(8);
        for (let i = 0; i < 8; ++i) this.keys[i] = null;
        /** @type {string[]} */
        this.marks = new Array(2);
        this.marks[1] = null;
      }
      /** @param {number} k @returns {number} */
      marked(k) { return this.marks[k & 1] === null ? 1 : 0; }
      /** @param {string} key @returns {number} */
      put(key) {
        let slot = key.length & 7;
        while (this.keys[slot] !== null && this.keys[slot] !== key) slot = (slot + 1) & 7;
        this.keys[slot] = key;
        return slot;
      }
      /** @returns {number} */
      grow() {
        const old = this.keys;
        this.keys = new Array(16);
        for (let i = 0; i < 16; ++i) this.keys[i] = null;
        let n = 0;
        for (let i = 0; i < old.length; ++i) if (old[i] !== null) { this.keys[i * 2] = old[i]; ++n; }
        return n;
      }
    }
    /** @param {number} k @returns {number} */
    function local(k) {
      const names = ["a", null, "ccc"];
      let s = 0;
      for (let i = 0; i < names.length; ++i) if (names[i] != null) s += names[i].length;
      return s;
    }
    /** @param {number} k @returns {number} */
    function broken(k) { const names = [null, "b"]; return names[k & 1].length; }
    /** @param {number} k @returns {number} */
    export function run(k) {
      const t = new Table();
      let r = t.put("ab") * 100 + t.put("cd") * 10 + t.put(k > 1 ? "ab" : "xyz");
      r = r * 10 + t.grow();
      r = r * 10 + t.put("ab");
      r = r * 10 + t.marked(k);
      return r * 10 + local(k) + (k > 5 ? broken(k) : 0);
    }
    """;

  /// <summary>A module none of whose string arrays holds null: the nullness of an array is of its type, module-wide.</summary>
  private const string PlainSource = """
    /** @param {number} k @returns {number} */
    export function run(k) {
      const names = ["a", "bb", "ccc"];
      names[k & 1] = "dddd";
      return names[0].length + names[1].length;
    }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("table.mjs", Source).Module!));

  [Test]
  public void AFieldGivenNull_HoldsOptions_StoredAsSomeAndNone() {
    var text = Emitted();
    Assert.That(text, Does.Contain("pub keys: RefCell<Vec<Option<Vec<u16>>>>,"));
    Assert.That(text, Does.Contain("let value1 = None;\n            self.keys.borrow_mut()[i as usize] = value1;"));
    Assert.That(text, Does.Contain("self.keys.borrow_mut()[index] = Some(key.to_vec());"));
  }

  [Test]
  public void AnElementTestedForNull_IsTestedInPlace_AndComparedAsAnOption() {
    var text = Emitted();
    Assert.That(text, Does.Contain("while self.keys.borrow()[i32::from(slot) as usize].is_some()"));
    Assert.That(text, Does.Contain(".as_deref() == Some(key))"));
  }

  [Test]
  public void AnElementCopiedBetweenTwoSuchArrays_IsTheOptionCloned() {
    var text = Emitted();
    Assert.That(text, Does.Contain("if old[i as usize].is_some() {"));
    Assert.That(text, Does.Contain("let value2 = old[i as usize].clone();"));
  }

  [Test]
  public void AnArrayMadeByNewArray_IsTheEmptyStringsCopiedAsSome()
    => Assert.That(Emitted(), Does.Contain("fn empty_strings(n: i32) -> Vec<Option<Vec<u16>>> {\n    let mut l: Vec<Vec<u16>> = Vec::new();")
      .And.Contain("    l.iter()\n        .cloned()\n        .map(Some)\n        .collect::<Vec<Option<Vec<u16>>>>()"));

  [Test]
  public void AnArrayOnlyEverGivenNull_IsTestedForIt()
    => Assert.That(Emitted(), Does.Contain("self.marks.borrow()[(ply_rs_f2i_wrap_i32(k) & 1) as usize].is_none()"));

  [Test]
  public void ALocalLiteralWithNull_HoldsNone_AndAnElementUsedAsAString_TrapsOnNull() {
    var text = Emitted();
    Assert.That(text, Does.Contain("let names: Vec<Option<Vec<u16>>> = vec![Some(ply_utf16(\"a\")), None, Some(ply_utf16(\"ccc\"))];"));
    Assert.That(text, Does.Contain("s += ply_non_null(&names[i as usize]).len() as i32 as f64;"));
    Assert.That(text, Does.Contain("fn ply_non_null<T>(value: &Option<T>) -> &T {\n    value.as_ref().expect(\"NullReference\")"));
  }

  private static string Function(string body) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("f.mjs", $$"""
    /** @param {string[]} a @returns {int32} */
    function count(a) { let r = 0; for (let i = 0; i < a.length; i++) r += a[i].length; return r; }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const a = ["ab", "c"]; if (n > 2) a[1] = null; {{body}} }
    """).Module!));

  [Test]
  public void ALiteralLentToAFunction_HoldsSome()
    => Assert.That(Function("return count(a) + count([\"x\"]);"), Does.Contain("fn count(a: &[Option<Vec<u16>>])").And.Contain("count(&[Some(ply_utf16(\"x\"))])"));

  [Test]
  public void ALiteralWithNullNothingTests_HoldsNone()
    => Assert.That(RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("g.mjs", """
      /** @param {int32} n @returns {int32} */
      export function g(n) { const a = ["ab", null]; return a[n & 1].length; }
      """).Module!)), Does.Contain("Some(ply_utf16(\"ab\")), None"));

  [TestCase("return [\"x\", \"yy\"].join(\"-\").length + (a[1] === null ? 1 : 0);", TestName = "AStringArrayJoined_KeepsEveryOneAVector")]
  [TestCase("return \"x,yy\".split(\",\")[1].length + (a[1] === null ? 1 : 0);", TestName = "AStringArraySplit_KeepsEveryOneAVector")]
  [TestCase("const r = [[\"x\"], [\"yy\", \"z\"]]; return r[1][n & 1].length + (a[1] === null ? 1 : 0);", TestName = "AStringArrayInAnArray_KeepsEveryOneAVector")]
  public void AModuleWithAStringArrayThatCannotHoldOptions_KeepsThemVectors(string body)
    => Assert.That(Function(body), Does.Not.Contain("Vec<Option<Vec<u16>>>").And.Not.Contain("[Option<Vec<u16>>]"));

  [Test]
  public void AModuleWithNoNullInItsStringArrays_KeepsThemVectors() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("plain.mjs", PlainSource).Module!));
    Assert.That(text, Does.Contain("let mut names: Vec<Vec<u16>> = [ply_utf16(\"a\"), ply_utf16(\"bb\"), ply_utf16(\"ccc\")].to_vec();"));
    Assert.That(text, Does.Not.Contain("Option<Vec<u16>>"));
  }

}
