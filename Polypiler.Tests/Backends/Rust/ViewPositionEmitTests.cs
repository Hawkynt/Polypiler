using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A writable view borrows its array for the whole helper call, so positions that read the array, as the clamp of
/// <c>subarray(begin, end)</c> asks for its length, are bound before the view (crypto/rfc3211wrap.js, #2845); a view only read,
/// and a view whose positions name no such array, keep their positions inline.
/// </summary>
[TestFixture]
public sealed class ViewPositionEmitTests {

  private static string Emitted(string declare, string use) {
    var module = JavaScriptFrontend.Import("view.mjs", $$"""
      /** @param {int32} n @returns {int32} */
      export function f(n) {
        {{declare}}
        const v = b.subarray(n, n + 4);
        {{use}}
        return b[n + 1] + b[0] * 10;
      }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [TestCase("const b = new Uint8Array(8);", "&mut b,", TestName = "AWrittenViewOfAnArray_BindsItsPositionsFirst")]
  [TestCase("/** @type {uint8[]} */\n  let b = null;\n  b = new Uint8Array(8);", "ply_non_null_mut(&mut b),", TestName = "AWrittenViewOfAnArrayThatMayBeNull_BindsItsPositionsFirst")]
  public void AWrittenView_BindsThePositionsThatReadItsArray(string declare, string borrowed) {
    var text = Emitted(declare, "v.fill(7);");
    Assert.That(text, Does.Contain("let start = ").And.Contain("let length = "));
    Assert.That(text, Does.Contain("ply_view_mut(" + borrowed).Or.Contain("ply_view_mut(" + borrowed.TrimEnd(',') + ", start, length)"));
  }

  [Test]
  public void AViewOnlyRead_KeepsItsPositionsInline()
    => Assert.That(Emitted("const b = new Uint8Array(8);", "b[0] = v[1];"), Does.Not.Contain("let start = "));

}
