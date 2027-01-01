using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>split</c> by a regular-expression literal every match of which is one code unit of a class or a maximal run of them (#2743,
/// classical/hill.js, classical/polybius.js). The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRegexSplitTests {

  private const string Source = """
    /** @param {string[]} a @returns {string} */ function show(a) { let s = a.length + ":"; for (const p of a) s += "[" + p + "]"; return s; }
    /** @returns {string} */ export function runs() { return show(" 1, 2;;3 : 4 ".split(/[\s,:;]+/)); }
    /** @returns {string} */ export function ws() { return show("a  b\tc".split(/\s+/)); }
    /** @returns {string} */ export function single() { return show("a,,b,".split(/,/)); }
    /** @returns {string} */ export function none() { return show("abc".split(/\s+/)); }
    /** @returns {string} */ export function empty() { return show("".split(/\s+/)); }
    /** @returns {string} */ export function only() { return show("   ".split(/\s+/)); }
    /** @returns {string} */ export function points() { return show("a,b;;\u{1F600},c".split(/[,;]/u)); }
    """;

  /// <summary>
  /// Happy path, boundaries and equivalence classes: runs of a class with matches at both ends, runs of white space, single code
  /// units with neighbouring and trailing matches, no match, the empty string and a string of matches only.
  /// </summary>
  [TestCase("runs", "6:[][1][2][3][4][]")]
  [TestCase("ws", "3:[a][b][c]")]
  [TestCase("single", "4:[a][][b][]")]
  [TestCase("none", "1:[abc]")]
  [TestCase("empty", "1:[]")]
  [TestCase("only", "2:[][]")]
  [TestCase("points", "5:[a][b][][\U0001F600][c]")]
  public void SplitByAClassOfCodeUnits_GivesThePiecesBetweenTheMatches(string function, string node) {
    var imported = JavaScriptFrontend.Import("split.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    Assert.That(IrInterpreter.Call(imported.Module!, function, []), Is.EqualTo(node), "interpreter");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method(function).Invoke(null, []), Is.EqualTo(node), "C#");
  }

  /// <summary>Error paths: a pattern of more than one class, and a limit beside a regular expression, stay refused.</summary>
  [TestCase("\"a1b\".split(/[0-9][a-z]/)", "matches more than one class of code units")]
  [TestCase("\"a b\".split(/\\p{L}/u)", "matches more than one class of code units")]
  [TestCase("\"a b\".split(/\\s+/, 1)", "split with a regular expression")]
  public void OtherPatterns_AreRefused(string call, string named) {
    var imported = JavaScriptFrontend.Import("split.mjs", $"/** @returns {{number}} */ export function f() {{ return {call}.length; }}\n");
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains(named, StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
