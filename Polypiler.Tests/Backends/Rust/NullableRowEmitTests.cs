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
      let r = h.run([k & 255, 2, 3]);
      h.setKey([k & 255, 9]);
      r = (r * 13 + h.run(null)) | 0;
      r = (r * 13 + h.run([4, k & 255])) | 0;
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

  private const string Accessor = """
    class Coder {
      constructor() {
        /** @type {int32} */
        this.mask = 3;
        /** @type {int32[][]} */
        this.rows = [];
        for (let i = 0; i < 4; ++i) this.rows.push([1024, 1024, 1024, 1024]);
      }
      /** @param {int32} at @returns {int32[]} */
      pick(at) {
        const index = (at & this.mask) ^ 1;
        return this.rows[index];
      }
    }
    class Encoder {
      constructor() {
        /** @type {int32} */
        this.low = 7;
      }
      /** @param {int32[]} probs @param {int32} i @param {int32} bit */
      bump(probs, i, bit) { probs[i] = (probs[i] + (bit ? 31 : -17)) | 0; this.low = (this.low * 3 + probs[i]) | 0; }
      /** @param {int32[]} probs @param {int32} i @returns {int32} */
      take(probs, i) { probs[i] = probs[i] >> 1; return probs[i] & 1; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const c = new Coder();
      const e = new Encoder();
      let s = 0;
      for (let n = 0; n < 12; ++n) {
        const probs = c.pick(n + k);
        e.bump(probs, n & 3, n & 1);
        s = (s << 1) + e.take(probs, (n + 1) & 3);
      }
      let t = 0;
      for (let i = 0; i < 4; ++i) for (let j = 0; j < 4; ++j) t = (t * 5 + c.rows[i][j]) | 0;
      return (t * 13 + s + e.low) | 0;
    }
    """;

  [Test]
  public void ARowAMethodPicksOfAFieldsList_IsNamedWhereTheListHoldsIt() {
    Assert.That(Problems(Accessor), Is.Empty);
    var text = Emitted(Accessor);
    Assert.That(text, Does.Contain("let index1: i32 = i64::from(n).wrapping_add(i64::from(k)) as i32 & c.mask.get() ^ 1;"));
    Assert.That(text, Does.Contain("ply_list_row_mut(&mut c.rows.borrow().clone().borrow_mut(), index1),"));
  }

  [TestCase("pick(at) { const index = this.helper(at); return this.rows[index]; }", TestName = "ARowAMethodPicksAfterAMethodCall_IsNotInlined")]
  [TestCase("pick(at) { this.mask = at; return this.rows[at & 3]; }", TestName = "ARowAMethodPicksAfterAStore_IsNotInlined")]
  public void AMethodThatDoesMoreThanPickARow_IsCalled(string pick) {
    const string Original = "  pick(at) {\n    const index = (at & this.mask) ^ 1;\n    return this.rows[index];\n  }";
    var source = Accessor.ReplaceLineEndings("\n").Replace(Original, "  /** @param {int32} at @returns {int32} */\n  helper(at) { return at & 3; }\n  " + pick, System.StringComparison.Ordinal);
    Assert.That(source, Does.Contain(pick));
    Assert.That(Problems(source), Has.Some.Contains("the variable 'probs' given a field's array or another one, and written"), "a call hands back a copy, which the writes would not reach");
  }

  /// <summary>An array that may be null and is made in place, handed to a virtual method that gives no array back (#2563).</summary>
  private const string Setter = """
    class Base {
      constructor() { /** @type {int32} */ this.n = 0; }
      /** @param {Uint8Array|null} k */
      setKey(k) { this.n = 1; }
      /** @returns {Uint8Array|null} */
      key() { return this.n > 1 ? new Uint8Array([1, 2]) : null; }
    }
    class Gcm extends Base {
      /** @param {Uint8Array|null} k */
      setKey(k) { this.n = k === null ? 0 : k.length; }
    }
    /** @param {int32} n @returns {int32} */
    export function run(n) {
      /** @type {Base} */
      let b = new Base();
      if (n > 0) b = new Gcm();
      b.n = n;
      b.setKey(b.key());
      return b.n;
    }
    """;

  [Test]
  public void AMadeArrayThatMayBeNull_GivenToAMethodGivingNoArray_IsLent()
    => Assert.That(Emitted(Setter), Does.Contain("Base::set_key(&*b, base_key(&*b).as_deref());"));

}
