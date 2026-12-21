using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Arrays on the paths of a function as Rust holds them (#2517), in the shapes of Spook, ACORN and Affine: a variable
/// given a field's array after a new one holds a copy, two new arrays returned on two paths are two owners one after
/// the other, a class whose array field may be null keeps it in the <c>RefCell</c> of an <c>Option</c>, and a choice
/// combined into a variable stands without parentheses.
/// </summary>
[TestFixture]
public sealed class ArrayPathEmitTests {

  private const string Source = """
    class S {
      constructor() { /** @type {int32[]} */ this.a = []; }
      /** @param {int32} n */
      set(n) { this.a = make(n); }
      /** @returns {int32} */
      sum() {
        /** @type {int32[]} */
        let ad = [];
        if (this.a) ad = this.a;
        let s = 0;
        for (let i = 0; i < ad.length; ++i) s += ad[i];
        return s;
      }
    }
    /** @param {int32} n @returns {int32[]} */
    function make(n) {
      if (n <= 0) {
        /** @type {int32[]} */
        const empty = [];
        return empty;
      }
      /** @type {int32[]} */
      const out = new Array(n);
      for (let i = 0; i < n; ++i) out[i] = (i * n + 1) | 0;
      return out;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const s = new S();
      let r = s.sum();
      for (let i = -1; i < k; ++i) { s.set(i); r = r * 5 + s.sum() + make(i).length; }
      return r;
    }
    """;

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("paths.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("paths.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void TheShapes_Build()
    => Assert.That(Problems(Source), Is.Empty);

  [Test]
  public void AFieldsArrayGivenAfterANewOne_IsACopy()
    => Assert.That(Emitted(Source), Does.Contain("ad = self.a.borrow().clone();"));

  [Test]
  public void TwoNewArraysReturnedOnTwoPaths_AreOwnedOneAfterTheOther() {
    var text = Emitted(Source);
    Assert.That(text, Does.Contain("let empty: Vec<i32> = Vec::new();\n        return empty;"));
    Assert.That(text, Does.Contain("let mut out: Vec<i32> = vec![0;"));
  }

  [Test]
  public void AnArrayFieldThatMayBeNull_IsAnOptionInACell()
    => Assert.That(Emitted(Source), Does.Contain("a: RefCell<Option<Vec<i32>>>,"));

  [Test]
  public void AChoiceCombinedIntoAVariable_HasNoParentheses() {
    var text = Emitted(Source);
    Assert.That(text, Does.Contain("s += if "));
    Assert.That(text, Does.Not.Contain("s += (if "));
  }

  /// <summary>The copy written: .NET would write the field's array through it.</summary>
  [Test]
  public void AFieldsArrayGivenAfterANewOne_AndWritten_IsRefused() {
    const string source = """
      class S {
        constructor() { /** @type {int32[]} */ this.a = [1, 2]; }
        /** @returns {int32} */
        bump() {
          /** @type {int32[]} */
          let ad = [0];
          if (this.a) ad = this.a;
          ad[0] = 5;
          return this.a[0];
        }
      }
      /** @returns {int32} */
      export function run() { return new S().bump(); }
      """;
    Assert.That(Problems(source), Has.Some.Contain("given a field's array or another one, and written"));
  }

  /// <summary>One new array returned on one path, written before: its variable is written, so mutable.</summary>
  [Test]
  public void ANewArrayWrittenAndReturned_IsMutable() {
    const string source = """
      /** @param {int32} n @returns {int32[]} */
      export function make(n) {
        /** @type {int32[]} */
        const out = new Array(2);
        out[0] = n;
        return out;
      }
      """;
    Assert.That(Emitted(source), Does.Contain("let mut out: Vec<i32>"));
  }

}
