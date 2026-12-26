using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A helper whose body is a <c>collect()</c>, inlined by O0500 (#2508): where a borrow alone takes it, the inlined body
/// names the helper's result type, <c>&amp;HEX.encode_utf16().collect::&lt;Vec&lt;u16&gt;&gt;()</c>, since the unsized
/// <c>[u16]</c> the borrow asks for cannot be collected into; so does one whose method is called or that is indexed
/// (#2563, block/frog.js), one compared with a string, as <c>&amp;[u16] == _</c> has several impls, and one in a branch of a
/// borrowed conditional (#3740, hash/hamsi.js). It names the type wherever it is inlined, a typed place included.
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
  public void AConstantATypedVariableTakes_NamesTheTypeAsWell()
    => Assert.That(Emitted(), Does.Contain("let t: Vec<u16> = HEX.encode_utf16().collect::<Vec<u16>>();"));

  private static string Sliced() {
    var module = JavaScriptFrontend.Import("digits.mjs", """
      const DIGITS = "0123456789";
      /** @param {number} i @returns {number} */
      export function f(i) { return parseInt(DIGITS.substring(i, i + 2), 10) + DIGITS.length; }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void AConstantWhoseLengthIsRead_NamesTheCollectedType()
    => Assert.That(Sliced(), Does.Contain("DIGITS.encode_utf16().collect::<Vec<u16>>().len()"));

  [Test]
  public void AConstantThatIsSliced_NamesTheCollectedType()
    => Assert.That(Sliced(), Does.Contain("&DIGITS.encode_utf16().collect::<Vec<u16>>()[").And.Not.Contain("collect()["));

  private static string Compared() {
    var module = JavaScriptFrontend.Import("variant.mjs", """
      const SPEC = "specification";
      /** @param {string} s @returns {number} */
      const OTHER = "other";
      /** @param {string} s @returns {number} */
      function size(s) { return s.length; }
      /** @param {string} s @returns {number} */
      export function f(s) { return (SPEC === s ? 1 : 0) + (s !== SPEC ? 2 : 0) + (s.length > SPEC.length ? 4 : 0) + size(s.length > 3 ? SPEC : OTHER); }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void AConstantComparedWithAString_NamesTheCollectedTypeOnEitherSide()
    => Assert.That(Compared(), Does.Contain("SPEC.encode_utf16().collect::<Vec<u16>>() == s").And.Contain("!(s == SPEC.encode_utf16().collect::<Vec<u16>>())")
      .And.Not.Contain("collect() ==").And.Not.Contain("== SPEC.encode_utf16().collect()"));

  [Test]
  public void AConstantInABranchOfABorrowedConditional_NamesTheCollectedType()
    => Assert.That(Compared(), Does.Contain("OTHER.encode_utf16().collect::<Vec<u16>>()").And.Not.Contain("OTHER.encode_utf16().collect()"));

}
