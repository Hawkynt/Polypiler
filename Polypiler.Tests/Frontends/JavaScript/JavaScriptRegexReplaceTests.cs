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
/// <c>replace</c> and <c>replaceAll</c> with a regular expression every match of which is one code unit of a class or a
/// maximal run of them (#2473): a walk over the code units. The expected texts are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRegexReplaceTests {

  private const string Source = """
    export function letters(s) { return s.replace(/[^A-Z]/g, ''); }
    export function j(s) { return s.replace(/J/g, 'I'); }
    export function spaces(s) { return s.replace(/\s+/g, ''); }
    export function run(s) { return s.replace(/[0-9]+/g, '#'); }
    export function first(s) { return s.replace(/[0-9]+/, '#'); }
    export function firstunit(s) { return s.replace(/[aeiou]/, '*'); }
    export function lazy(s) { return s.replace(/x+?/g, 'y'); }
    export function one(s) { return s.replace(/x{1}/g, 'yy'); }
    export function icase(s) { return s.replace(/[a-c]/gi, '-'); }
    export function all(s) { return s.replaceAll(/_/g, ` `); }
    export function dollar(s) { return s.replace(/-/g, '$$'); }
    export function surrogate(s) { return s.replace(/[\uD800-\uDBFF]/g, '?'); }
    export function group(s) { return s.replace(/(?:[xy])+/g, '.'); }
    export function never(s) { return s.replace(/[^\s\S]/g, '!'); }
    export function again(s) { return s.replace(/[^A-Z]/g, '') + s.replace(/[^A-Z]/g, '-'); }
    export function points(s) { return s.replace(/[a-c]/gu, '_'); }
    export function firstpoints(s) { return s.replace(/[,;]+/u, '-'); }
    export function brace(s) { return s.replace(/\u{e9}/gu, '$$'); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("replace.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the empty subject, no match, a match at either end, the whole subject one
  /// run; one unit, a greedy run, a lazy run and <c>{1}</c>; with and without <c>g</c>; the flag <c>i</c>; a negated class,
  /// an escape class, a group, a class of no unit; <c>$$</c>; half of a surrogate pair.
  /// </summary>
  [TestCase("letters", "", "")]
  [TestCase("letters", "HELLO WORLD", "HELLOWORLD")]
  [TestCase("letters", "Hello, World!", "HW")]
  [TestCase("letters", "abc", "")]
  [TestCase("letters", "ABC", "ABC")]
  [TestCase("letters", "A1B2C3", "ABC")]
  [TestCase("j", "JJAJ", "IIAI")]
  [TestCase("j", "none", "none")]
  [TestCase("spaces", " a  b\t\nc ", "abc")]
  [TestCase("spaces", "   ", "")]
  [TestCase("spaces", "x\uFEFFy\u00A0z", "xyz")]
  [TestCase("run", "a12b345c6", "a#b#c#")]
  [TestCase("run", "123", "#")]
  [TestCase("run", "abc", "abc")]
  [TestCase("run", "1a", "#a")]
  [TestCase("first", "a12b345c6", "a#b345c6")]
  [TestCase("first", "abc", "abc")]
  [TestCase("firstunit", "education", "*ducation")]
  [TestCase("firstunit", "xyz", "xyz")]
  [TestCase("lazy", "xxaxx", "yyayy")]
  [TestCase("one", "xxax", "yyyyayy")]
  [TestCase("icase", "AbCdabc", "---d---")]
  [TestCase("all", "a_b__c", "a b  c")]
  [TestCase("all", "_", " ")]
  [TestCase("dollar", "a-b-c", "a$b$c")]
  [TestCase("group", "axyyxbx", "a.b.")]
  [TestCase("never", "ab", "ab")]
  [TestCase("again", "aBc", "B-B-")]
  public void Replace_IsWhatNodeGives(string function, string subject, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, [subject]), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, [subject]), Is.EqualTo(expected));
  }

  /// <summary>Boundary: a class of high surrogates replaces half of a pair, as node does; a lone surrogate cannot stand in an attribute.</summary>
  [Test]
  public void HalfOfAPair_IsReplaced() {
    Assert.That(IrInterpreter.Call(_imported.Module!, "surrogate", ["a\uD83D\uDE00b"]), Is.EqualTo("a?\uDE00b"));
    Assert.That(_compiled.Method("surrogate").Invoke(null, ["a\uD83D\uDE00b"]), Is.EqualTo("a?\uDE00b"));
  }

  /// <summary>The flag u (#3768) over a class of code units: a pair of surrogates beside a match stays whole, with and without <c>g</c>.</summary>
  [TestCase("points", "a,b;;\U0001F600,cab\u00E9", "_,_;;\U0001F600,___\u00E9")]
  [TestCase("points", "\U0001F600a\U0001F600", "\U0001F600_\U0001F600")]
  [TestCase("points", "", "")]
  [TestCase("firstpoints", "a,b;;\U0001F600,cab\u00E9", "a-b;;\U0001F600,cab\u00E9")]
  [TestCase("brace", "a,b;;\U0001F600,cab\u00E9", "a,b;;\U0001F600,cab$")]
  public void ReplaceUnderU_IsWhatNodeGives(string function, string subject, string expected) => this.Replace_IsWhatNodeGives(function, subject, expected);

  /// <summary>Two calls of the same pattern share one function of the module.</summary>
  [Test]
  public void SamePattern_SharesItsFunction()
    => Assert.That(_imported.Module!.Functions.Count(function => function.Name.StartsWith("$replace", System.StringComparison.Ordinal)), Is.EqualTo(15));

  /// <summary>Error paths: every other pattern, replacement and flag is refused by name.</summary>
  [TestCase("s.replace(/^a*ab/g, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/ab$/, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/^a$/, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/^(a|b)/, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/ab/g, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/a*/g, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/a|b/g, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/a{2,}/g, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/\\p{L}/gu, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/[\\u{10000}-\\u{10FFFF}]/gu, '')", "replace with a regular expression that matches more than one class of code units")]
  [TestCase("s.replace(/[^a]/gu, '')", "a regular expression with the flag u and a set that takes a lone surrogate")]
  [TestCase("s.replace(/a/giu, '')", "a regular expression with the flags i and u together")]
  [TestCase("s.replace(/a/m, '')", "a regular expression with the flag m")]
  [TestCase("s.replace(/a/gy, '')", "a regular expression with the flag y")]
  [TestCase("s.replace(/a/g, s)", "replace with a replacement that is no constant, which may hold a $ pattern")]
  [TestCase("s.replace(/a/g, '[$&]')", "replace of a regular expression with the pattern $& in its replacement")]
  [TestCase("s.replace(/a/g, '$1')", "replace of a regular expression with the pattern $1 in its replacement")]
  [TestCase("s.replaceAll(/a/, '')", "replaceAll with a regular expression without the flag g, which throws a TypeError")]
  public void OtherShape_IsRefused(string call, string reason) {
    var result = JavaScriptFrontend.Import("refused.mjs", $"/** @param {{string}} s */ export function f(s) {{ return {call}; }}");
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(reason));
  }

  /// <summary>A <c>$</c> that starts no pattern stays as it is, as in node: <c>"a-b".replace(/-/g, "$x$")</c> is <c>"a$x$b"</c>.</summary>
  [Test]
  public void LoneDollar_StaysAsItIs() {
    var module = JavaScriptFrontend.Import("dollar.mjs", "/** @param {string} s */ export function f(s) { return s.replace(/-/g, '$x$'); }").Module!;
    Assert.That(IrInterpreter.Call(module, "f", ["a-b"]), Is.EqualTo("a$x$b"));
  }

}
