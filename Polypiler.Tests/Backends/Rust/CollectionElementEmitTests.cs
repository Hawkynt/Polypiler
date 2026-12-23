using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Elements of a list Rust held no type for (#2812): an optional number, the <c>decoded</c> list of ecc/lt-codes.js that starts as
/// nulls, an <c>Option</c> read as it is, a copy, from a variable and from a list a call gives; an array of strings, a row of the key
/// grid of classical/playfair.js, a vector of strings.
/// </summary>
[TestFixture]
public sealed class CollectionElementEmitTests {

  private static string Emitted(string source) {
    var imported = JavaScriptFrontend.Import("elements.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(imported.Module!));
  }

  [Test]
  public void AListOfOptionalNumbers_IsAVectorOfOptions() {
    var text = Emitted("""
      /** @param {int32} n @returns {uint8[]} */
      function holes(n) { /** @type {uint8[]} */ const d = []; for (let i = 0; i < n; ++i) d.push(null); return d; }
      /** @param {int32} n @returns {int32} */
      export function run(n) { const d = holes(n); d[0] = 5; let m = 0; for (let i = 0; i < d.length; ++i) if (d[i] === null) m++; return m + (holes(n)[0] === null ? 10 : 0); }
      """);
    Assert.That(text, Does.Contain("Vec<Option<u8>>"), text);
    Assert.That(text, Does.Not.Contain("].clone()"), text);
  }

  [Test]
  public void AListOfStringArrays_IsAVectorOfVectorsOfStrings() {
    var text = Emitted("""
      /** @param {string} key @returns {string} */
      export function run(key) { /** @type {string[][]} */ const g = []; g.push([key, key + "!"]); return g[0][1]; }
      """);
    Assert.That(text, Does.Contain("Vec<Vec<Vec<u16>>>"), text);
  }

}
