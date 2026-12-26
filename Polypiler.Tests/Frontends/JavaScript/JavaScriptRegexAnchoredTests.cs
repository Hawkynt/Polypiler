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
/// <c>replace</c> with a regular expression anchored at one end (#2854): <c>=+$</c> strips the padding of Base32, <c>^perk[-_]?</c>
/// a prefix. A walk from the anchored end takes what each atom may. The expected texts are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRegexAnchoredTests {

  private const string Source = """
    export function padding(s) { return s.replace(/=+$/, ''); }
    export function prefix(s) { return s.replace(/^perk[-_]?/, ''); }
    export function prefixCase(s) { return s.replace(/^perk[-_]?/i, ''); }
    export function emptyEnd(s) { return s.replace(/=*$/, 'x'); }
    export function emptyEndAll(s) { return s.replace(/=*$/g, 'x'); }
    export function bounded(s) { return s.replace(/={1,2}$/, 'x'); }
    export function exactly(s) { return s.replace(/={2}$/, 'x'); }
    export function emptyStart(s) { return s.replace(/^x?/g, '-'); }
    export function runStart(s) { return s.replace(/^a*/g, '-'); }
    export function never(s) { return s.replace(/[^\s\S]$/, '!'); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("anchored.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: padding stripped, none, only padding, padding inside, the empty subject; a
  /// prefix with and without its separator, one not at the start, the flag <c>i</c>; an atom that may match nothing at the end, with
  /// and without <c>g</c>; a count with a bound, on it, inside and outside; an empty match at the start; a class of no unit.
  /// </summary>
  [TestCase("padding", "MZXW6===", "MZXW6")]
  [TestCase("padding", "MZ=XW", "MZ=XW")]
  [TestCase("padding", "", "")]
  [TestCase("padding", "===", "")]
  [TestCase("padding", "A=", "A")]
  [TestCase("prefix", "perk-x", "x")]
  [TestCase("prefix", "perkx", "x")]
  [TestCase("prefix", "xperk", "xperk")]
  [TestCase("prefix", "per", "per")]
  [TestCase("prefix", "perk", "")]
  [TestCase("prefixCase", "PERK_y", "y")]
  [TestCase("emptyEnd", "a==", "ax")]
  [TestCase("emptyEndAll", "a==", "axx")]
  [TestCase("emptyEndAll", "ab", "abx")]
  [TestCase("emptyEndAll", "", "x")]
  [TestCase("bounded", "a===", "a=x")]
  [TestCase("bounded", "a=", "ax")]
  [TestCase("bounded", "a", "a")]
  [TestCase("exactly", "a=", "a=")]
  [TestCase("exactly", "a==", "ax")]
  [TestCase("emptyStart", "ab", "-ab")]
  [TestCase("emptyStart", "xab", "-ab")]
  [TestCase("runStart", "aab", "-b")]
  [TestCase("runStart", "", "-")]
  [TestCase("never", "ab", "ab")]
  public void Replace_IsWhatNodeGives(string function, string subject, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, [subject]), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, [subject]), Is.EqualTo(expected));
  }

  /// <summary>Two calls of one anchored pattern share one function of the module; with <c>^</c> the flag <c>g</c> shares it too.</summary>
  [Test]
  public void SamePattern_SharesItsFunction() {
    var module = JavaScriptFrontend.Import("shared.mjs", "export function f(s) { return s.replace(/^a/, '') + s.replace(/^a/g, '') + s.replace(/a$/, '') + s.replace(/a$/g, ''); }").Module!;
    Assert.That(module.Functions.Count(function => function.Name.StartsWith("$replaceAnchored", System.StringComparison.Ordinal)), Is.EqualTo(3));
  }

  /// <summary>The atoms <see cref="RegexOperations.Anchored"/> reads, and the patterns it leaves to others.</summary>
  [TestCase("=+$", "", true, 1)]
  [TestCase("^perk[-_]?", "", false, 5)]
  [TestCase("^(?:ab)", "", null, 0)]
  [TestCase("a", "", null, 0)]
  [TestCase("a$b", "", null, 0)]
  [TestCase("^a+?", "", null, 0)]
  [TestCase("^a?a", "", null, 0)]
  [TestCase("^a?b", "", false, 2)]
  public void Anchored_ReadsTheAtoms(string pattern, string flags, bool? atEnd, int atoms) {
    var read = RegexOperations.Anchored(pattern, flags);
    Assert.That(read?.AtEnd, Is.EqualTo(atEnd));
    Assert.That(read?.Atoms.Count ?? 0, Is.EqualTo(atoms));
  }

}
