using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.JavaScript.Semantics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>s.localeCompare(t)</c> on ASCII strings (#3007): ICU's root collation, which node uses for its default locale where that
/// leaves ASCII as root has it - the letters before case, punctuation and digits in ICU's order, the control characters
/// ignorable, the weights those of CLDR 48's allkeys_CLDR.txt. A code unit beyond U+007F raises an error by name, which the caveat
/// <c>js-locale-compare</c> announces. The expected values are node's (node 22, ICU 78).
/// </summary>
[TestFixture]
public sealed class JavaScriptLocaleCompareTests {

  private const string Source = """
    /** @param {string} a @param {string} b @returns {number} */
    export function compare(a, b) { return a.localeCompare(b); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("collate.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: letters, case only after the letters tie, ICU's order of punctuation, digits
  /// and letters, equal and empty strings, a prefix, the ignorable control characters U+0001 and U+007F inside a string.
  /// </summary>
  [TestCase("A", "B", -1)]
  [TestCase("B", "A", 1)]
  [TestCase("a", "B", -1)]
  [TestCase("a", "A", -1)]
  [TestCase("A", "a", 1)]
  [TestCase("ab", "Aa", 1)]
  [TestCase("Ab", "ab", 1)]
  [TestCase("z", "Z", -1)]
  [TestCase("Z", "a", 1)]
  [TestCase("_", "-", -1)]
  [TestCase("-", "0", -1)]
  [TestCase("0", "a", -1)]
  [TestCase("9", "a", -1)]
  [TestCase("$", "0", -1)]
  [TestCase("~", "$", -1)]
  [TestCase("\t", "\n", -1)]
  [TestCase(" ", "_", -1)]
  [TestCase("a b", "ab", -1)]
  [TestCase("a", "a", 0)]
  [TestCase("", "", 0)]
  [TestCase("", "\u0001", 0)]
  [TestCase("a\u0001b", "ab", 0)]
  [TestCase("a\u007fB", "ab", 1)]
  [TestCase("abc", "ab", 1)]
  [TestCase("ab", "abc", -1)]
  [TestCase("KEYWORD", "KEYWORDS", -1)]
  public void LocaleCompare_IsWhatNodeGives(string a, string b, int node) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "compare", [a, b])), Is.EqualTo(node));
    Assert.That(Convert.ToDouble(_compiled.Method("compare").Invoke(null, [a, b])), Is.EqualTo(node));
  }

  private static readonly string Fixture = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "javascript", "collation");

  /// <summary>The pairs of a recording of <c>record.mjs</c>: the two strings and node's result.</summary>
  private static IEnumerable<(string A, string B, int Node)> Pairs(IEnumerable<string> lines)
    => lines.Where(line => line.Length > 0).Select(line => line.Split('\t'))
      .Select(fields => (JsonSerializer.Deserialize<string>(fields[0])!, JsonSerializer.Deserialize<string>(fields[1])!, int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture)));

  /// <summary>Equivalence classes: the 2000 pairs of the committed recording, every ASCII code unit among them, give node's result in the interpreter and in C#.</summary>
  [Test]
  public void RecordedPairs_GiveWhatNodeGave() {
    var pairs = Pairs(File.ReadLines(Path.Combine(Fixture, "golden", "pairs.golden"))).ToList();
    Assert.That(pairs, Has.Count.EqualTo(2000));
    var method = _compiled.Method("compare");
    var wrong = pairs.Where(pair => Convert.ToInt32(IrInterpreter.Call(_imported.Module!, "compare", [pair.A, pair.B])) != pair.Node
      || Convert.ToInt32(method.Invoke(null, [pair.A, pair.B])) != pair.Node).Take(5).ToList();
    Assert.That(wrong, Is.Empty);
  }

  /// <summary>The proof of the table: 300,000 pairs node computes now agree with the translation in C#.</summary>
  [Test]
  [Category("ExternalInterop")]
  public void NodeOnManyPairs_AgreesWithTheTable() {
    var start = new ProcessStartInfo("node", [Path.Combine(Fixture, "record.mjs"), "300000"]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    var pairs = Pairs(output.ReplaceLineEndings("\n").Split('\n')).ToList();
    Assert.That(pairs, Has.Count.EqualTo(300000));
    var method = _compiled.Method("compare");
    Assert.That(pairs.Where(pair => Convert.ToInt32(method.Invoke(null, [pair.A, pair.B])) != pair.Node).Take(5), Is.Empty);
  }

  /// <summary>The module announces the caveat of the strings beyond ASCII; one without localeCompare does not.</summary>
  [Test]
  public void Caveat_IsAnnouncedWhereLocaleCompareIsCalled() {
    Assert.That(_imported.Caveats.Select(caveat => caveat.Id), Does.Contain(JavaScriptFrontend.LocaleCompareCaveat));
    var other = JavaScriptFrontend.Import("other.mjs", "/** @param {string} s */ export function f(s) { return s.length; }");
    Assert.That(other.Caveats.Select(caveat => caveat.Id), Does.Not.Contain(JavaScriptFrontend.LocaleCompareCaveat));
  }

  /// <summary>Error paths and the boundary of ASCII: U+0080 and U+00E9 in either operand raise the named error, U+007F does not.</summary>
  [TestCase("\u0080", "a")]
  [TestCase("a", "caf\u00e9")]
  public void BeyondAscii_RaisesTheNamedError(string a, string b) {
    Assert.That(() => IrInterpreter.Call(_imported.Module!, "compare", [a, b]), Throws.Exception.With.Message.Contains(JsHelpers.CollationMessage));
    var thrown = Assert.Throws<TargetInvocationException>(() => _compiled.Method("compare").Invoke(null, [a, b]))!;
    Assert.That(thrown.InnerException, Is.InstanceOf<NotSupportedException>());
    Assert.That(thrown.InnerException!.Message, Is.EqualTo(JsHelpers.CollationMessage));
  }

  /// <summary>The module takes the two functions of the collation and its table, and the targets accept them.</summary>
  [Test]
  public void Module_TakesTheCollation_AndPythonAcceptsIt() {
    var module = _imported.Module!;
    Assert.That(module.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "compare", JsHelpers.LocaleCompare, JsHelpers.CollationKey }));
    Assert.That(module.Constants.Select(constant => constant.Name), Is.EqualTo(new[] { "PlyJsCollationWeights" }));
    Assert.That(module.Constants[0].Values, Has.Count.EqualTo(128 * 3));
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
  }

  /// <summary>Error paths: a locales or options argument, and none at all, stay refused by name.</summary>
  [TestCase("return a.localeCompare(b, \"de\");", "localeCompare with locales or options, which depend on the locale")]
  [TestCase("return a.localeCompare(b, undefined, { sensitivity: \"base\" });", "localeCompare with locales or options, which depend on the locale")]
  [TestCase("return a.localeCompare();", "localeCompare with 0 arguments")]
  [TestCase("return a.toLocaleUpperCase();", "toLocaleUpperCase, which depends on the locale")]
  public void LocalesOrOptions_AreRefusedByName(string body, string refusal) {
    var imported = JavaScriptFrontend.Import("refused.mjs", $"/** @param {{string}} a @param {{string}} b */ export function f(a, b) {{ {body} }}");
    Assert.That(imported.Module, Is.Null);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(refusal));
  }

}
