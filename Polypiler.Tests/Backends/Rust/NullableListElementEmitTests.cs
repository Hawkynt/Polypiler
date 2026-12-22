using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Lists of arrays that may hold null (#2455): <c>new Array(n)</c> of arrays is a list of <c>Option&lt;Vec&lt;T&gt;&gt;</c>,
/// its arrays stored as <c>Some(..)</c>, read through <c>ply_non_null</c> and written in place with the index bound first.
/// </summary>
[TestFixture]
public sealed class NullableListElementEmitTests {

  private const string Source = """
    /** @param {number} n @returns {number} */
    export function f(n) {
      const rows = new Array(n);
      for (let i = 0; i < n; ++i) rows[i] = [i, i + 1];
      rows[0][1] = 7;
      let s = 0;
      for (let i = 0; i < n; ++i) s += rows[i][1];
      return s;
    }
    /** @param {number[]} a @returns {number} */
    function first(a) { return a === null ? -1 : a[0]; }
    /** @param {number} n @returns {number} */
    export function k(n) { const rows = new Array(2); rows[0] = [n]; return first(rows[0]) + first(rows[1]); }
    /** @returns {number} */
    export function h() { const rows = new Array(2); rows[1] = [4]; return rows[0] == null ? -1 : rows[0].length; }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("rows.mjs", Source).Module!));

  [Test]
  public void AListOfArraysThatStartsEmpty_HoldsOptions_StoredAsSome() {
    var text = Emitted();
    Assert.That(text, Does.Contain("let mut rows: Vec<Option<Vec<f64>>> = nulls0("));
    Assert.That(text, Does.Contain("rows.push(Some(t3));"));
  }

  [Test]
  public void AnArrayOfTheList_WrittenInPlace_BindsTheIndexFirst()
    => Assert.That(Emitted(), Does.Contain("let at = ply_list_index(0, rows.len());\n    ply_non_null_mut(&mut rows[at])[1] = 7.0;"));

  [Test]
  public void AnArrayOfTheList_WhereAParameterThatMayBeNullTakesIt_IsItsSlotBorrowed()
    => Assert.That(Emitted(), Does.Contain("first(rows[ply_list_index(0, rows.len())].as_deref())"));

  [Test]
  public void AnArrayOfTheList_TestedForNull_IsItsSlot()
    => Assert.That(Emitted(), Does.Contain("if rows[ply_list_index(0, rows.len())].is_none() {"));

}
