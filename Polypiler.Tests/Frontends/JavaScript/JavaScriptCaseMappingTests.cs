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
/// <c>toUpperCase</c> and <c>toLowerCase</c> (#2470): Unicode's default full case mapping, a mapping that
/// may grow the string, the final sigma rule in the lower one, astral code points by their pairs and lone
/// surrogates kept. The expected texts are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptCaseMappingTests {

  private const string Source = """
    export function up(s) { return s.toUpperCase(); }
    export function low(s) { return s.toLowerCase(); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("case.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the empty string, one code unit, code points no mapping
  /// changes, simple mappings, mappings to several code points, title-case letters, a sigma alone, after a
  /// cased letter, before a cased letter across case-ignorable marks and at the end behind them, astral
  /// letters.
  /// </summary>
  [TestCase("", "", "")]
  [TestCase("a", "A", "a")]
  [TestCase("Hello World 123!", "HELLO WORLD 123!", "hello world 123!")]
  [TestCase("straße", "STRASSE", "straße")]
  [TestCase("\u0130stanbul", "\u0130STANBUL", "i\u0307stanbul")]
  [TestCase("ﬁsh", "FISH", "ﬁsh")]
  [TestCase("ﬃ", "FFI", "ﬃ")]
  [TestCase("\u0149", "\u02BCN", "\u0149")]
  [TestCase("\u0390", "\u0399\u0308\u0301", "\u0390")]
  [TestCase("ǅ", "Ǆ", "ǆ")]
  [TestCase("Σ", "Σ", "σ")]
  [TestCase("ΣΑΣ", "ΣΑΣ", "σας")]
  [TestCase("ΌΣΟΣ ΣΑΣ.", "ΌΣΟΣ ΣΑΣ.", "όσος σας.")]
  [TestCase("aΣ", "AΣ", "aς")]
  [TestCase("AΣ\u0301b", "AΣ\u0301B", "aσ\u0301b")]
  [TestCase("AΣ\u0301", "AΣ\u0301", "aς\u0301")]
  [TestCase("\U00010428\U00010410", "\U00010400\U00010410", "\U00010428\U00010438")]
  public void CaseMapping_IsWhatNodeGives(string text, string upper, string lower) {
    Assert.That(IrInterpreter.Call(_imported.Module!, "up", [text]), Is.EqualTo(upper));
    Assert.That(IrInterpreter.Call(_imported.Module!, "low", [text]), Is.EqualTo(lower));
    Assert.That(_compiled.Method("up").Invoke(null, [text]), Is.EqualTo(upper));
    Assert.That(_compiled.Method("low").Invoke(null, [text]), Is.EqualTo(lower));
  }

  /// <summary>
  /// Boundaries: a lone surrogate stays as it is - before a letter, after one, at the end and before a pair - and a pair
  /// after it is still mapped. The texts stand in code, because an attribute cannot hold a lone surrogate.
  /// </summary>
  [Test]
  public void LoneSurrogate_StaysAsItIs() {
    foreach (var (text, upper, lower) in new[] {
      ("\ud800x", "\ud800X", "\ud800x"), ("x\udc00Y", "X\udc00Y", "x\udc00y"), ("\ud801", "\ud801", "\ud801"),
      ("\ud801\ud801\udc00", "\ud801\ud801\udc00", "\ud801\ud801\udc28")
    }) {
      Assert.That(IrInterpreter.Call(_imported.Module!, "up", [text]), Is.EqualTo(upper));
      Assert.That(IrInterpreter.Call(_imported.Module!, "low", [text]), Is.EqualTo(lower));
      Assert.That(_compiled.Method("up").Invoke(null, [text]), Is.EqualTo(upper));
      Assert.That(_compiled.Method("low").Invoke(null, [text]), Is.EqualTo(lower));
    }
  }

  /// <summary>A module takes only the functions and tables of the mapping it calls: the upper one reads neither the lower table nor the properties of the final sigma rule.</summary>
  [Test]
  public void Module_TakesOnlyWhatItCalls() {
    var module = JavaScriptFrontend.Import("up.mjs", "export function up(s) { return s.toUpperCase(); }").Module!;
    Assert.That(module.Constants.Select(constant => constant.Name), Is.EqualTo(new[] { "PlyJsUpperKeys", "PlyJsUpperValues" }));
    Assert.That(module.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "up", "PlyJsUpperIndex", "PlyJsCodePointAt", "PlyJsStrUpper" }));
  }

  /// <summary>A module without case mapping takes none of it.</summary>
  [Test]
  public void Module_WithoutCaseMapping_TakesNone() {
    var module = JavaScriptFrontend.Import("none.mjs", "/** @param {string} s */ export function f(s) { return s.trim(); }").Module!;
    Assert.That(module.Constants, Is.Empty);
    Assert.That(module.Functions.Select(function => function.Name), Is.EqualTo(new[] { "f" }));
  }

}
