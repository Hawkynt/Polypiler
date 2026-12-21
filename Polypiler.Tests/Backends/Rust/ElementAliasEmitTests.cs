using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A variable that names an element of a list of arrays (#2484): read as the element where each use stands, the list
/// borrowed for that use, wherever the element stays the one the variable names; a store into it binds the list's slot
/// first. Where something may change the list or the position while the variable lives, it stays refused.
/// </summary>
[TestFixture]
public sealed class ElementAliasEmitTests {

  private static string Emitted(string source) {
    var module = JavaScriptFrontend.Import("rows.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("rows.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void ARowOfALocalList_IsWrittenInPlace() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; t[1][2] = n; return t[1][2]; }
      """);
    Assert.That(text, Does.Contain("let mut t: Vec<Vec<u8>> = vec![vec![0; 4], vec![0; 4]];"));
    Assert.That(text, Does.Contain("let at = ply_list_index(1, t.len());\n        t[at][2] = "));
  }

  /// <summary>A row of a local list lent to a function that writes it: the position, which reads the list's length, is bound before the list is borrowed (#2520).</summary>
  [Test]
  public void ARowOfALocalList_LentToAWriter_HasItsPositionBoundFirst() {
    var text = Emitted("""
      /** @param {uint8[]} r */
      function bump(r) { r[0] = r[0] + 1; }
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; for (let j = 0; j < 2; ++j) bump(t[j]); bump(t[1]); return t[1][0] + n; }
      """);
    Assert.That(text, Does.Contain("let at = ply_list_index(j, t.len());"));
    Assert.That(text, Does.Contain("&mut t[at]"));
    Assert.That(text, Does.Not.Contain("&mut t[ply_list_index("));
  }

  [Test]
  public void ARowOfAFieldAndOfAModulesList_IsWrittenInPlace() {
    var text = Emitted("""
      const SB = [new Uint8Array(4), new Uint8Array(4)];
      class P {
        constructor() { /** @type {uint8[][]} */ this.b = [new Uint8Array(4), new Uint8Array(4)]; /** @type {number} */ this.k = 1; }
        /** @param {number} v @returns {number} */
        g(v) { this.b[this.k][2] = v; SB[1][3] = v; return this.b[1][2] + SB[1][3]; }
      }
      /** @param {number} n @returns {number} */
      export function f(n) { const p = new P(); const q = p; q.g(n); return p.g(n + 1); }
      """);
    Assert.That(text, Does.Contain("self.b.borrow().clone().borrow_mut()[at][2] = "));
    Assert.That(text, Does.Contain("SB.with(|sb| sb.borrow().clone()).borrow_mut()[at1][3] = "));
  }

  [Test]
  public void ARowNamedByAnElementOfTheData_IsSteppedInPlace() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function h(n) {
        /** @type {int32[][]} */ const counts = [];
        for (let i = 0; i < 4; ++i) counts.push(new Int32Array(4));
        /** @type {uint8[]} */ const d = [1, 2, 1, 3, 1, n & 3];
        for (let i = 1; i < d.length; ++i) { /** @type {int32[]} */ const row = counts[d[i - 1]]; ++row[d[i]]; }
        return counts[1][2] * 10 + counts[2][1];
      }
      """);
    Assert.That(text, Does.Contain("let old = counts["));
    Assert.That(text, Does.Not.Contain("let row"));
  }

  [Test]
  public void ARowNamedByAnElementOfAnArrayNothingWrites_IsTheRow() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function k(n) {
        /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)];
        const d = new Int32Array([1, 0, 1]);
        for (let i = 0; i < d.length; ++i) { const row = t[d[i]]; row[i] = n + i; }
        return t[1][0] + t[1][2] + t[0][1];
      }
      """);
    Assert.That(text, Does.Contain("let at = ply_list_index(d[i as usize], t.len());"));
  }

  /// <summary>
  /// Boundaries (#2549): a row whose position something there may change - an element of an array of the row's type,
  /// a variable assigned after the row is named - is read at the position its declaration took, as JavaScript reads it.
  /// </summary>
  [Test]
  public void ARowNamedByAnElementOfAnArrayOfItsType_IsReadAtThePositionItWasNamedAt() {
    const string source = """
      /** @param {number} n @returns {number} */
      export function k(n) {
        /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)];
        const d = new Uint8Array([1, 0, 1]);
        for (let i = 0; i < d.length; ++i) { const row = t[d[i]]; row[i] = n + i; }
        return t[1][0];
      }
      """;
    Assert.That(Problems(source), Is.Empty);
    Assert.That(Emitted(source), Does.Contain("let row_at: i32 = i32::from(d[i as usize]);"));
  }

  [Test]
  public void ARowWhosePositionChangesWhileItLives_IsReadAtThePositionItWasNamedAt() {
    const string source = """
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; let k = 0; const row = t[k]; k = 1; row[2] = n; return t[0][2] + k; }
      """;
    Assert.That(Problems(source), Is.Empty);
    Assert.That(Emitted(source), Does.Contain("let row_at: i32 = k;"));
  }

  [Test]
  public void ARowWhoseListIsPassedOnWhileItLives_IsRefused()
    => Assert.That(Problems("""
      /** @param {uint8[][]} rows @returns {number} */
      function first(rows) { return rows[0][0]; }
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; const row = t[1]; row[2] = first(t); row[3] = n; return t[1][3]; }
      """), Has.Some.Contain("given a field's array or another one, and written"));

}
