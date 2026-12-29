using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// No import ends with an empty module (#4146): a file whose translation would hold no function, no type and no public constant - values a
/// module hands out that the frontend cannot write yet, or nothing at all - is refused by name, never written as a module a caller finds empty.
/// </summary>
[TestFixture]
public sealed class JavaScriptEmptyModuleTests {

  private const string Umd = "(function (root, factory) {\n  if (typeof module === 'object' && module.exports) module.exports = factory(); else root.X = factory();\n}(this, function () {\n"
    + "  'use strict';\n  /** @type {uint32[][]} */\n  const B = Object.freeze([Object.freeze([1, 2]), Object.freeze([3, 4])]);\n  const S = ['a', 'b'];\n  return { B, S };\n}));\n";

  private static ImportResult Import(string file, string source)
    => file.EndsWith(".mjs", System.StringComparison.Ordinal) ? JavaScriptFrontend.Import(file, source) : JavaScriptFrontend.Import(file, source, read: _ => null);

  /// <summary>Error path: each shape of file whose module would be empty is refused, with no module.</summary>
  [TestCase("m.js", Umd, TestName = "Empty: a UMD factory that hands out values alone")]
  [TestCase("m.js", "(function () { const T = [1, 2]; })();", TestName = "Empty: an IIFE that hands out nothing")]
  [TestCase("m.js", "(function () { const T = Object.freeze([1, 2]); })();", TestName = "Empty: an IIFE that freezes a table it hands out nowhere")]
  [TestCase("m.js", "\"use strict\"; const T = Object.freeze([1, 2]); module.exports = { T };", TestName = "Empty: CommonJS handing out a frozen table")]
  [TestCase("m.mjs", "export const T = Object.freeze([1, 2]);", TestName = "Empty: an ES module exporting a frozen table")]
  [TestCase("m.js", "\"use strict\"; module.exports = { X };", TestName = "Empty: an export of a name nothing declares")]
  [TestCase("m.js", "(function (root, factory) { module.exports = factory(); }(this, function () { 'use strict'; return {}; }));", TestName = "Empty: a factory that returns an empty object")]
  public void AnImportThatWouldBeEmpty_IsRefused(string file, string source) {
    var result = Import(file, source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Is.EqualTo(new[] { (JavaScriptFrontend.Unsupported, "'a file without a function' is not supported yet") }));
  }

  /// <summary>Happy path and equivalence: a module with one function, a class, or functions a factory hands out translates as before.</summary>
  [TestCase("m.mjs", "export function f() { return 1; }", TestName = "Kept: one exported function")]
  [TestCase("m.mjs", "function f() { return 1; }", TestName = "Kept: one function nobody exports")]
  [TestCase("m.mjs", "export class C { constructor() { this.v = 1; } get() { return this.v; } }", TestName = "Kept: a class")]
  [TestCase("m.js", "(function (root, factory) { module.exports = factory(); }(this, function () { 'use strict'; function f() { return 1; } return { f }; }));", TestName = "Kept: a factory that hands out a function")]
  public void AnImportWithAMember_Translates(string file, string source) {
    var result = Import(file, source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Count + result.Module.Types.Count, Is.GreaterThan(0));
  }

}
