using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Writes through an array a list holds (#2785): an element given to a function that writes it changes the list, and a
/// loop over the list whose body writes through its variable walks the list by index, so that the write reaches the list.
/// </summary>
[TestFixture]
public sealed class ElementWriteEmitTests {

  private const string Source = """
    /** @param {number[]} a */
    function clear(a) { for (let i = 0; i < a.length; i++) a[i] = 0; }
    /** @param {number[]} a @returns {number} */
    function sum(a) { let s = 0; for (let i = 0; i < a.length; i++) s += a[i]; return s; }
    /** @param {number} n @returns {number} */
    export function byIndex(n) { const rows = [[n, 1], [n, 2]]; for (let i = 0; i < rows.length; i++) clear(rows[i]); return rows[0][0]; }
    /** @param {number} n @returns {number} */
    export function byLoop(n) { const rows = [[n, 1], [n, 2]]; for (const r of rows) clear(r); return rows[1][1]; }
    /** @param {number} n @returns {number} */
    export function stored(n) { const rows = [[n, 1], [n, 2]]; for (const r of rows) { r[0] = r.length + n; } return rows[1][0]; }
    /** @param {number} n @returns {number} */
    export function reads(n) { const rows = [[n, 1], [n, 2]]; let s = 0; for (const r of rows) s += sum(r); return s; }
    /** @param {number} n @returns {number} */
    export function reassigned(n) { const rows = [[n, 1], [n, 2]]; let s = 0; for (let r of rows) { r = [n]; clear(r); s += r.length; } return s + rows[0][0]; }
    /** @param {number[][]} rows */
    function wipe(rows) { for (const r of rows) clear(r); }
    /** @param {number} n @returns {number} */
    export function passed(n) { const rows = [[n, 1]]; wipe(rows); return rows[0][1]; }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("rows.mjs", Source).Module!));

  private static string Function(string text, string name) {
    var start = text.IndexOf("fn " + name + "(", StringComparison.Ordinal);
    Assert.That(start, Is.GreaterThanOrEqualTo(0), name);
    var end = text.IndexOf("\n}\n", start, StringComparison.Ordinal);
    return text[start..end];
  }

  [Test]
  public void AnElementGivenToAFunctionThatWritesIt_ChangesTheList() {
    var byIndex = Function(Emitted(), "by_index");
    Assert.That(byIndex, Does.Contain("let mut rows: Vec<Vec<f64>>"));
    Assert.That(byIndex, Does.Contain("&mut rows[at]"));
  }

  [Test]
  public void ALoopWhoseBodyWritesThroughItsVariable_WalksTheListByIndex() {
    var byLoop = Function(Emitted(), "by_loop");
    Assert.That(byLoop, Does.Not.Contain("entry.clone()"), "no copy of the element is written (#2785)");
    Assert.That(byLoop, Does.Contain("let mut rows: Vec<Vec<f64>>"));
    Assert.That(byLoop, Does.Contain("&mut rows[at]"));
  }

  [Test]
  public void ALoopWhoseBodyStoresIntoItsVariable_WalksTheListByIndex() {
    var stored = Function(Emitted(), "stored");
    Assert.That(stored, Does.Not.Contain("entry.clone()"));
    Assert.That(stored, Does.Contain("let mut rows: Vec<Vec<f64>>"));
  }

  [Test]
  public void ALoopWhoseBodyOnlyReadsItsVariable_IteratesTheList() {
    var reads = Function(Emitted(), "reads");
    Assert.That(reads, Does.Contain("for entry in rows.iter()"));
    Assert.That(reads, Does.Contain("let rows: Vec<Vec<f64>>"), "a list nobody writes is no mut");
  }

  [Test]
  public void ALoopThatAssignsItsVariable_IteratesTheList()
    => Assert.That(Function(Emitted(), "reassigned"), Does.Contain("for entry in rows.iter()"));

  [Test]
  public void AListParameterWhoseElementsAreWrittenThroughALoop_IsMutable() {
    var text = Emitted();
    Assert.That(Function(text, "wipe"), Does.Contain("rows: &mut Vec<Vec<f64>>"));
    Assert.That(Function(text, "passed"), Does.Contain("wipe(&mut rows)"));
  }

  /// <summary>Equivalence classes and boundaries of the loops the walk by index leaves alone, and of the ones it takes.</summary>
  private const string Kinds = """
    /** @param {number[]} a */
    function clear(a) { for (let i = 0; i < a.length; i++) a[i] = 0; }
    /** @param {number[][]} t @returns {number} */
    function count(t) { return t.length; }
    /** @param {number} n @returns {number} */
    export function stepped(n) { const rows = [[n, 1], [n, 2]]; for (const r of rows) { r[0]++; } return rows[1][0]; }
    /** @param {number} n @returns {number} */
    export function nested(n) { const rows = [[n, 1], [n, 2]]; const rAt = n; for (const r of rows) { if (n > 0) { { clear(r); } } } return rows[1][0] + rAt; }
    /** @param {number} n @returns {number} */
    export function named(n) { const rows = [[n, 1], [n, 2]]; let s = 0; for (const r of rows) { clear(r); s += rows.length; } return s; }
    /** @param {number} n @returns {number} */
    export function kept(n) { const rows = [[n, 1], [n, 2]]; /** @type {number[][]} */ const keep = []; for (const r of rows) { clear(r); keep.push(r); } return keep.length; }
    /** @param {number} n @returns {number} */
    /** @param {number} n @returns {number} */
    export function given(n) { const rows = [[n, 1], [n, 2]]; let s = 0; for (const r of rows) { clear(r); s += count(rows); } return s; }
    /** @param {number} n @returns {number} */
    export function captured(n) { const rows = [[n, 1], [n, 2]]; let s = 0; for (const r of rows) { clear(r); /** @returns {number} */ const f = () => r[1]; s += f(); } return s; }
    """;

  private static string KindsEmitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("kinds.mjs", Kinds).Module!));

  [Test]
  public void ALoopThatStepsAnElementOfItsVariable_WalksTheListByIndex()
    => Assert.That(Function(KindsEmitted(), "stepped"), Does.Not.Contain("entry.clone()"));

  [Test]
  public void ALoopThatWritesItsVariableInNestedBlocks_WalksTheListByIndex_ItsIndexNamedApartFromAVariableOfTheName() {
    var nested = Function(KindsEmitted(), "nested");
    Assert.That(nested, Does.Not.Contain("entry.clone()"));
    Assert.That(nested, Does.Contain("r_at1"), "rAt is taken by a variable of the source");
  }

  [Test]
  public void ALoopWhoseBodyMeasuresTheList_WalksItByIndex()
    => Assert.That(Function(KindsEmitted(), "named"), Does.Not.Contain("entry.clone()"));

  [Test]
  public void ALoopWhoseBodyHandsTheListOn_IteratesIt()
    => Assert.That(Function(KindsEmitted(), "given"), Does.Not.Contain("r_at"));

  [Test]
  public void ALoopWhoseBodyHandsItsVariableOn_IteratesTheList()
    => Assert.That(Function(KindsEmitted(), "kept"), Does.Not.Contain("r_at"));

  [Test]
  public void ALoopWhoseVariableALambdaInlinedReads_WalksTheListByIndex()
    => Assert.That(Function(KindsEmitted(), "captured"), Does.Not.Contain("entry.clone()"));

}
