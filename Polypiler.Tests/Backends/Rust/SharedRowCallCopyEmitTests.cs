using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A row of a shared list written by a call that reads another row of the same list, <c>copyWord(T[i], T[i - 1])</c>
/// (aead/tiaoxin.js, #3160): where the two positions cannot meet and the callee only reads the second row, that row is
/// copied before the list is borrowed for the first; otherwise it stays refused.
/// </summary>
[TestFixture]
public sealed class SharedRowCallCopyEmitTests {

  private static string Source(string call) => """
    /** @param {uint8[]} dest @param {uint8[]} src */
    function copyWord(dest, src) { for (let i = 0; i < 4; ++i) dest[i] = src[i]; }
    /** @param {uint8[]} dest @param {uint8[]} src */
    function copyOrZero(dest, src) { for (let i = 0; i < 4; ++i) dest[i] = src ? src[i] : 0; }
    /** @param {uint8[]} a @param {uint8[]} b */
    function swapWord(a, b) { for (let i = 0; i < 4; ++i) { const t = a[i]; a[i] = b[i]; b[i] = t; } }
    class Box {
      constructor() {
        /** @type {uint8[][]} */
        this.T3 = [];
        for (let i = 0; i < 3; ++i) this.T3.push(new Uint8Array(4));
        /** @type {uint8[][]} */
        this.T4 = [];
        for (let i = 0; i < 4; ++i) this.T4.push(new Uint8Array(4));
      }
      /** @param {uint8[][]} T @param {uint8[]} M */
      round(T, M) {
        const s = T.length;
        let j = 0;
        for (let i = s - 1; i > 0; --i) { CALL; j = i; }
        for (let i = 0; i < 4; ++i) T[0][i] ^= M[i];
      }
      /** @param {int32} n @returns {int32} */
      step(n) {
        const m = new Uint8Array(4);
        m[0] = n;
        this.round(this.T3, m);
        this.round(this.T4, m);
        return this.T3[1][0] + this.T4[0][0];
      }
    }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const b = new Box(); b.step(n); return b.step(n + 1); }
    """.Replace("CALL", call, System.StringComparison.Ordinal);

  private static string[] Problems(string call)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("rows.mjs", Source(call)).Module!).Select(problem => problem.Message)];

  [TestCase("copyWord(T[i], T[i - 1])", Description = "the row before")]
  [TestCase("copyWord(T[i - 1], T[i])", Description = "the row after")]
  public void AnotherRowRead_IsCopiedFirst(string call) {
    var module = JavaScriptFrontend.Import("rows.mjs", Source(call)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Match(@"let row =\s+\w+\.borrow\(\)\["));
    Assert.That(text, Does.Contain("ply_list_row_mut("));
    Assert.That(text, Does.Match(@",\s+&row,?\s*\)"));
  }

  [Test]
  public void AnotherRowReadByAParameterThatMayBeNull_IsCopiedFirstAsSome() {
    var module = JavaScriptFrontend.Import("rows.mjs", Source("copyOrZero(T[i], T[i - 1]); copyOrZero(M, null)")).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Match(@"Some\(&row\)"));
  }

  [Test]
  public void RowsOfTwoConstants_AreCopiedFirst() {
    var module = JavaScriptFrontend.Import("rows.mjs", Source("copyWord(T[1], T[0])")).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Match(@"let row =\s+\w+\.borrow\(\)\["));
  }

  [TestCase("copyWord(T[i], T[i])", Description = "the same position")]
  [TestCase("copyWord(T[1], T[1])", Description = "the same constant")]
  [TestCase("copyWord(T[i], T[j])", Description = "two variables, which may meet")]
  [TestCase("copyWord(T[i], T[0])", Description = "a variable and a constant, which may meet")]
  [TestCase("swapWord(T[i], T[i - 1])", Description = "the second row written too")]
  public void AnotherRowThatMayBeTheSameOrIsWritten_IsRefused(string call)
    => Assert.That(Problems(call), Has.Some.Contain("an array a shared list holds written in place"));

  [TestCase("T[0].fill(0)", Description = "a row of a constant position")]
  [TestCase("T[i].fill(7)", Description = "a row of a variable position")]
  [TestCase("T[i - 1].fill(s)", Description = "a value of a variable")]
  public void ARowFilled_IsFilledInPlace(string call) {
    // aead/tiaoxin.js: this.T6[4].fill(0) of a list the object keeps and hands to its rounds.
    var module = JavaScriptFrontend.Import("rows.mjs", Source(call)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Match(@"ply_list_row_mut\(&mut t\.borrow_mut\(\), [^;]+\)\s*\.fill\("));
  }

  [TestCase("T[T[0][0]].fill(0)", Description = "a position that reads the list")]
  [TestCase("T[0].fill(T[1][0])", Description = "a value that reads the list")]
  public void ARowFilledFromTheListItself_IsRefused(string call)
    => Assert.That(Problems(call), Has.Some.Contain("an array a shared list holds written in place"));

}
