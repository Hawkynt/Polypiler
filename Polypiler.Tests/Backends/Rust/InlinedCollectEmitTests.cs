using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A helper whose body is a <c>collect()</c>, inlined by O0500 (#2508): where a borrow alone takes it, the inlined body
/// names the helper's result type, <c>&amp;HEX.encode_utf16().collect::&lt;Vec&lt;u16&gt;&gt;()</c>, since the unsized
/// <c>[u16]</c> the borrow asks for cannot be collected into; where a typed place takes it, the place decides.
/// </summary>
[TestFixture]
public sealed class InlinedCollectEmitTests {

  private static string Emitted() {
    var module = JavaScriptFrontend.Import("hex.mjs", """
      const HEX = "0a1b";
      /** @param {string} s @returns {number} */
      function hexValue(s) { let v = 0; for (let i = 0; i < s.length; ++i) v = v * 16 + parseInt(s[i], 16); return v; }
      /** @param {number} n @returns {number} */
      export function f(n) { const t = HEX; return hexValue(HEX) + t.length + n; }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void AConstantLentToAFunction_NamesTheCollectedType()
    => Assert.That(Emitted(), Does.Contain("hex_value(&HEX.encode_utf16().collect::<Vec<u16>>())"));

  [Test]
  public void AConstantATypedVariableTakes_LeavesTheTypeToTheVariable()
    => Assert.That(Emitted(), Does.Contain("let t: Vec<u16> = HEX.encode_utf16().collect();"));

}
