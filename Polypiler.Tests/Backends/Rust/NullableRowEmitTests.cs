using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Arrays that may be null handed back or lent, and rows of shared lists written in place (#2551), in the shapes of
/// constant-weight, folded-reed-solomon, norx, kupyna and darkcrypt-unicorn-e: a parameter that may be null given back,
/// a getter's copy that may be null lent, a row of a shared list lent to a function that writes it, and an element of a
/// shared list a list holds written.
/// </summary>
[TestFixture]
public sealed class NullableRowEmitTests {

  private const string Shapes = """
    class Holder {
      constructor() {
        /** @type {uint8[]} */
        this._key = null;
        /** @type {uint8[]} */
        this.kept = null;
      }
      /** @param {uint8[]} value */
      setKey(value) { this._key = [...value]; }
      get key() { return this._key ? [...this._key] : null; }
      /** @param {uint8[]} data @returns {uint8[]} */
      unfold(data) { return data; }
      /** @param {uint8[]} k @param {uint8[]} d @returns {int32} */
      sum(k, d) {
        let s = 0;
        if (k) for (let i = 0; i < k.length; i++) s = s * 31 + k[i];
        if (d) for (let i = 0; i < d.length; i++) s = (s * 7 + d[i]) | 0;
        return s;
      }
      /** @param {uint8[]} data @returns {int32} */
      run(data) {
        this.kept = this.unfold(data);
        return this.sum(this.key, this.kept);
      }
    }
    /** @param {int32} w @param {uint8[]} row */
    function spread(w, row) { for (let i = 0; i < row.length; i++) row[i] = (w >>> (i * 8)) & 255; }
    /** @param {uint8[]} row @returns {int32} */
    function pack(row) { let w = 0; for (let i = 0; i < row.length; i++) w |= row[i] << (i * 8); return w; }
    /** @param {uint8[][]} s */
    function mix(s) {
      for (let i = 0; i < s.length; i++) spread(pack(s[i]) ^ 0x01020304, s[i]);
    }
    class Box {
      constructor() {
        /** @type {uint8[][]} */
        this.rows = [];
      }
      /** @param {int32} n */
      build(n) {
        for (let i = 0; i < n; i++) this.rows.push([i, i + 1, i + 2, i + 3]);
        mix(this.rows);
      }
    }
    /** @param {int32} n @returns {int32} */
    function nested(n) {
      /** @type {int32[][]} */
      const a = new Array(n);
      /** @type {int32[][]} */
      const b = new Array(n);
      for (let i = 0; i < n; i++) { a[i] = [0, 0]; b[i] = [0, 0]; }
      /** @type {int32[][][]} */
      const ek = [a, b];
      const which = 1;
      for (let i = 0; i < n; i++) { ek[which][i][0] = i * 3; ek[0][i][1] = i + 5; }
      let r = 0;
      for (let i = 0; i < n; i++) r = r * 11 + ek[0][i][1] + ek[1][i][0];
      return r;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const h = new Holder();
      let r = h.run([k, 2, 3]);
      h.setKey([k & 255, 9]);
      r = (r * 13 + h.run(null)) | 0;
      r = (r * 13 + h.run([4, k])) | 0;
      const box = new Box();
      box.build(k % 4 + 2);
      for (let i = 0; i < box.rows.length; i++) r = (r * 17 + pack(box.rows[i])) | 0;
      return (r * 19 + nested(k % 5 + 1)) | 0;
    }
    """;

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("rows.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("rows.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void TheShapes_Build()
    => Assert.That(Problems(Shapes), Is.Empty);

  [Test]
  public void AParameterThatMayBeNullHandedBack_IsTheOptionOfItsBorrow()
    => Assert.That(Emitted(Shapes), Does.Contain("pub fn unfold<'a>(&self, data: Option<&'a [u8]>) -> Option<&'a [u8]> {"));

  [Test]
  public void TheOptionACallMakes_IsLentWhereItStands()
    => Assert.That(Emitted(Shapes), Does.Contain("self.sum(self.key().as_deref(), self.kept.borrow().as_deref())"));

  [Test]
  public void ARowOfASharedListLentToAFunctionThatWritesIt_IsBorrowedForTheCall() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("let value = pack(&s.borrow()[ply_list_index(i, s.borrow().len())]) ^ 16909060;"));
    Assert.That(text, Does.Contain("spread(value, ply_list_row_mut(&mut s.borrow_mut(), i))"));
    Assert.That(text, Does.Contain("fn ply_list_row_mut<T>(list: &mut [T], index: i32) -> &mut T {"));
  }

  [Test]
  public void AnElementOfASharedListAListHolds_IsWrittenInPlace()
    => Assert.That(Emitted(Shapes), Does.Contain("ply_non_null_mut(&mut ek[ply_list_index(0, ek.len())].clone().borrow_mut()[at1])[1] ="));

  [TestCase("spread(pack(s[i]), s[i]);", TestName = "ARowLentAfterACallThatReadsTheList_BuildsWithTheCallBoundFirst")]
  [TestCase("spread(s.length, s[i]);", TestName = "ARowLentAfterAScalarOfTheList_Builds")]
  public void ARowOfASharedList_LentAfterScalars(string call) {
    var source = $$"""
      /** @param {int32} w @param {uint8[]} row */
      function spread(w, row) { for (let i = 0; i < row.length; i++) row[i] = w & 255; }
      /** @param {uint8[]} row @returns {int32} */
      function pack(row) { return row[0]; }
      class Box {
        constructor() {
          /** @type {uint8[][]} */
          this.rows = [];
        }
        fill() {
          for (let i = 0; i < 2; i++) this.rows.push([i, i + 3]);
        }
        mix() { const s = this.rows; for (let i = 0; i < s.length; i++) {{call}} }
      }
      /** @returns {int32} */
      export function run() { const b = new Box(); b.fill(); b.mix(); return b.rows[1][0]; }
      """;
    Assert.That(Problems(source), Is.Empty);
    Assert.That(Emitted(source), Does.Contain("ply_list_row_mut(&mut s.borrow_mut(), i))"));
  }

  [Test]
  public void ARowLentAfterAnArgumentThatCalls_IsRefused() {
    const string source = """
      /** @param {uint8[]} row @param {int32} w */
      function spread(row, w) { for (let i = 0; i < row.length; i++) row[i] = w & 255; }
      /** @param {uint8[]} row @returns {int32} */
      function pack(row) { return row[0]; }
      /** @param {uint8[][]} s */
      function mix(s) { for (let i = 0; i < s.length; i++) spread(s[i], pack(s[0])); }
      class Box {
        constructor() {
          /** @type {uint8[][]} */
          this.rows = [];
        }
        fill() {
          for (let i = 0; i < 2; i++) this.rows.push([i, i + 3]);
        }
        go() { mix(this.rows); }
      }
      /** @returns {int32} */
      export function run() { const b = new Box(); b.fill(); b.go(); return b.rows[1][0]; }
      """;
    Assert.That(Problems(source), Has.Some.Contains("an array a shared list holds written in place"));
  }

  [Test]
  public void AnArrayThatMayBeNullHandedBackWritten_IsRefused()
    => Assert.That(Problems("""
      /** @param {uint8[]} a @returns {uint8[]} */
      function pick(a) { if (a) a[0] = 1; return a; }
      /** @returns {int32} */
      export function run() { const x = pick(null); const y = pick([5, 6]); return (x ? 1 : 0) + y[0]; }
      """), Has.Some.Contains("an exclusively borrowed array result that may be null"));

  [Test]
  public void ARowThatMayBeNullOfAListOfItsOwn_IsLentExclusivelyWhereItStands() {
    const string source = """
      /** @param {int32} w @param {uint8[]} row */
      function spread(w, row) { if (row) for (let i = 0; i < row.length; i++) row[i] = w & 255; }
      /** @param {int32} n @returns {int32} */
      export function run(n) {
        /** @type {uint8[][]} */
        const rows = new Array(n);
        for (let i = 0; i < n; i++) if (i != 1) rows[i] = [i, i + 3];
        for (let i = 0; i < n; i++) spread(i * 7, rows[i]);
        return rows[0][1] + rows[2][0];
      }
      """;
    Assert.That(Problems(source), Is.Empty);
    Assert.That(Emitted(source), Does.Contain("rows[at].as_deref_mut()"));
  }

  [Test]
  public void ASharedListGivenToAMethodItsClassSelects_IsTheCloneOfItsRc() {
    const string source = """
      class Base {
        constructor() {
          /** @type {int32[][]} */
          this.s = [];
        }
        /** @param {int32[][]} s */
        shift(s) { s.push([1]); }
        /** @returns {int32} */
        rounds() { const s = this.s; for (let r = 0; r < 3; r++) this.shift(s); return s.length; }
      }
      class Wide extends Base {
        /** @param {int32[][]} s */
        shift(s) { s.push([2]); s.push([3]); }
      }
      /** @param {Base} b @returns {int32} */
      function count(b) { return b.rounds(); }
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        return count(new Wide()) * 10 + count(new Base());
      }
      """;
    Assert.That(Problems(source), Is.Empty);
    Assert.That(Emitted(source), Does.Contain("Base::shift(this, Rc::clone(&s));"));
  }

}
