using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The closure a list's search calls on each element (#2814): its parameter a name no variable of the function has, as the value
/// sought may be a variable named <c>element</c>, the element of a loop of ecc/online-code.js - of integers, of floating-point
/// numbers (SameValue) and of objects (identity).
/// </summary>
[TestFixture]
public sealed class SearchClosureEmitTests {

  private static string Emitted(string source) {
    var imported = JavaScriptFrontend.Import("search.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(imported.Module!));
  }

  [Test]
  public void TheSoughtVariableNamedElement_IsNotTheClosuresParameter() {
    var text = Emitted("""
      class P { constructor() { /** @type {int32} */ this.v = 1; } }
      /** @param {int32[]} xs @param {number[]} fs @returns {int32} */
      export function run(xs, fs) {
        /** @type {int32[]} */ const seen = [];
        for (const element of xs) if (seen.indexOf(element) < 0) seen.push(element);
        /** @type {number[]} */ const floats = [];
        for (const element of fs) if (!floats.includes(element)) floats.push(element);
        /** @type {P[]} */ const ps = [new P(), new P()];
        let found = 0;
        for (const element of ps) found += ps.indexOf(element);
        return seen.length * 100 + floats.length * 10 + found;
      }
      """);
    Assert.That(text, Does.Not.Contain("|element| element == &element"), text);
    Assert.That(text, Does.Contain("|element1|"), text);
  }

}
