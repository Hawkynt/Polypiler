using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// No import ends with an empty module (#4146): a file whose translation would hold no function, no type and no value it
/// hands out is refused by name, never written as a module a caller finds empty. One that hands out values alone is a module of them (#4140).
/// </summary>
[TestFixture]
public sealed class JavaScriptEmptyModuleTests {

  private static ImportResult Import(string file, string source)
    => file.EndsWith(".mjs", System.StringComparison.Ordinal) ? JavaScriptFrontend.Import(file, source) : JavaScriptFrontend.Import(file, source, read: _ => null);

  /// <summary>Error path: each shape of file whose module would be empty is refused, with no module.</summary>
  [TestCase("m.js", "(function () { const T = [1, 2]; })();", TestName = "Empty: an IIFE that hands out nothing")]
  [TestCase("m.js", "(function () { const T = Object.freeze([1, 2]); })();", TestName = "Empty: an IIFE that freezes a table it hands out nowhere")]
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
