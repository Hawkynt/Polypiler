using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A JavaScript module that hands out values and no function (#4140): tables and constants a CommonJS, ES or UMD module exports are a
/// module of those values, and a file that hands out nothing at all is refused by name rather than written as an empty module.
/// </summary>
[TestFixture]
public sealed class JavaScriptValuesOnlyModuleTests {

  internal const string Umd = "(function (root, factory) {\n  if (typeof module === 'object' && module.exports) module.exports = factory(); else root.X = factory();\n}(this, function () {\n"
    + "  'use strict';\n  /** @type {uint32[][]} */\n  const B = Object.freeze([Object.freeze([1, 2]), Object.freeze([3, 4])]);\n  const S = ['a', 'b'];\n  return { B, S };\n}));\n";

  /// <summary>The names the module hands out as values: its public globals and public constants.</summary>
  private static IReadOnlyList<string> Exported(IrModule module)
    => [.. module.Globals.Where(global => global.IsPublic).Select(global => global.Name).Concat(module.Constants.Where(constant => constant.IsPublic).Select(constant => constant.Name)).Order(StringComparer.Ordinal)];

  private static ImportResult Import(string file, string source)
    => file.EndsWith(".mjs", StringComparison.Ordinal) ? JavaScriptFrontend.Import(file, source) : JavaScriptFrontend.Import(file, source, read: _ => null);

  private static IEnumerable<Diagnostic> Errors(ImportResult result) => result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

  /// <summary>Happy path, equivalence and boundaries: each way a module hands out values alone, one value or several, gives a module of them.</summary>
  [TestCase("m.js", "\"use strict\"; const T = Object.freeze([1, 2, 3]); const N = 5; module.exports = { T, N };", "N,T")]
  [TestCase("m.mjs", "export const T = [1, 2, 3]; export const N = 5;", "N,T")]
  [TestCase("m.js", Umd, "B,S")]
  [TestCase("m.mjs", "export const T = Object.freeze([1, 2]);", "T")]
  [TestCase("m.js", "\"use strict\"; const N = 5; module.exports = { N };", "N")]
  [TestCase("m.mjs", "export const N = 5;", "N")]
  [TestCase("m.js", "\"use strict\"; exports.K = [7, 8];", "K")]
  public void AModuleThatHandsOutValuesAlone_IsAModuleOfThem(string file, string source, string names) {
    var result = Import(file, source);
    Assert.That(Errors(result), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions, Is.Empty);
    Assert.That(Exported(result.Module), Is.EqualTo(names.Split(',')));
  }

  /// <summary>Equivalence: a statement such a module runs as it loads is its initializer, no function of its own, and runs in the translation (#3710).</summary>
  [TestCase("m.js", "\"use strict\"; const N = 5; console.log('loaded'); module.exports = { N };")]
  [TestCase("m.mjs", "export const N = 5; console.log('loaded');")]
  public void AModuleOfValuesThatRunsAStatement_KeepsBoth(string file, string source) {
    var result = Import(file, source);
    Assert.That(Errors(result), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Exported(result.Module!), Is.EqualTo(new[] { "N" }));
    Assert.That(result.Module!.Functions.Select(function => function.Name), Is.EqualTo(new[] { result.Module.Initializer }));
  }

  /// <summary>Error path: a file that hands out nothing, or only a name nothing declares, is refused by name and no empty module is written.</summary>
  [TestCase("m.js", "\"use strict\"; const T = [1, 2];")]
  [TestCase("m.mjs", "const T = [1, 2];")]
  [TestCase("m.js", "\"use strict\"; module.exports = { X };")]
  [TestCase("m.mjs", "")]
  [TestCase("m.js", "\"use strict\"; const N = 5; console.log(String(N));")]
  public void AFileThatHandsOutNothing_IsRefused(string file, string source) {
    var result = Import(file, source);
    Assert.That(result.Module, Is.Null);
    Assert.That(Errors(result).Select(diagnostic => diagnostic.Message), Has.Some.Contains("'a file without a function' is not supported yet"));
  }

}
