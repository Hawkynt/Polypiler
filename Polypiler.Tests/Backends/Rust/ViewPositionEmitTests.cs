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


  private const string Writers = """
    /** @param {uint8[]} b */
    function twice(b) { b[0] = (b[0] * 2) & 255; }
    /** @param {uint8[]} b */
    function again(b) { twice(b); }
    /** @param {uint8[]} b @returns {int32} */
    function peek(b) { return b[0]; }
    /** @param {uint8[]} b @returns {int32} */
    function look(b) { return peek(b); }
    """;

  private static string Viewed(string call)
    => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("views.mjs", Writers
      + "\n/** @returns {int32} */\nexport function run() { const s = new Uint8Array(32); s[16] = 3; const v = s.subarray(16, 32); " + call + " return s[16]; }\n").Module!));

  /// <summary>
  /// A view handed to a function that writes the view it takes, directly or through another call, is an exclusive borrow
  /// (#2861, aead/orange.js): of the variable and of the parameters on the way; one handed only to readers stays shared,
  /// though their parameters are records equal to the writers'.
  /// </summary>
  [TestCase("twice(v);", true)]
  [TestCase("again(v);", true)]
  [TestCase("look(v);", false)]
  public void ViewHandedToAWriter_IsAnExclusiveBorrow(string call, bool written) {
    var text = Viewed(call);
    Assert.That(text, written ? Does.Contain("fn twice(b: &mut [u8])") : Does.Contain("fn look(b: &[u8])").And.Contain("fn peek(b: &[u8])"), text);
    if (call.StartsWith("again", System.StringComparison.Ordinal))
      Assert.That(text, Does.Contain("fn again(b: &mut [u8])"), text);
    Assert.That(text, written ? Does.Contain("&mut ") : Does.Not.Contain("let v = &mut"), text);
  }

}
