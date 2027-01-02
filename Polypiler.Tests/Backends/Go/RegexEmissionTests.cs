using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A test of a regular expression in Go (#2994): which patterns Go's <c>regexp</c>, which matches code
/// points, decides as ECMA-262 does on code units, and how they are written: one that matches half of a surrogate
/// pair tests a text of such halves (#4689). What they match is run by the
/// Go layer (<c>be-go-strings.feature</c>). A match with its groups (#4557) is found by a helper, whose spans
/// <c>be-go-regex.feature</c> compares with the interpreter's.
/// </summary>
[TestFixture]
public sealed class RegexEmissionTests {

  private static readonly IrLocal _s = L("s", IrType.String);

  private static IrModule Testing(string pattern, string flags = "") => Returning(IrType.Bool, [_s], RegexOperations.Test(R(_s), pattern, flags));

  [TestCase(@"^[0-9A-Fa-f]*$", "", "^[0-9A-Fa-f]*$")]
  [TestCase(@"^ab+?c{2,3}$", "", "^ab+?c{2,3}$")]
  [TestCase(@"a", "i", "[Aa]")]
  [TestCase(@"(?:a|(b)) \x7f\u20ac", "", @"(?:a|(b)) \\x{7F}\\x{20AC}")]
  [TestCase(@"\.\*\+\?\(\)\[\]\{\}\|\^\$\\\-\/~", "", @"\\.\\*\\+\\?\\(\\)\\[\\]\\{\\}\\|\\^\\$\\\\\\-/~")]
  [TestCase(@"[]", "", @"[^\\x00-\\x{10FFFF}]")]
  [TestCase(@"a{02}", "", "a{2}")]
  [TestCase(@"a{0}b{00,1}", "", "a{0}b{0,1}")]
  [TestCase(@"[^0-9]", "", @"[\\x{0}-/:-\\x{FFFF}\\x{10000}-\\x{10FFFF}]")]
  [TestCase(@"([^b]+)", "", @"[\\x{0}-ac-\\x{FFFF}\\x{10000}-\\x{10FFFF}]")]
  [TestCase(@"[a\ud800-\udfff]", "", @"[a\\x{D800}-\\x{DFFF}\\x{10000}-\\x{10FFFF}]")]
  public void Pattern_IsWrittenInTheSyntaxOfGo(string pattern, string flags, string expected) {
    var text = Emit(Testing(pattern, flags));
    Assert.That(text, Does.Contain($"var plyPattern = regexp.MustCompile(\"{expected}\")").And.Contain("return plyPattern.MatchString(s)").And.Contain("import \"regexp\""));
  }

  /// <summary>Each half of a surrogate pair is the code point 0x100000 above it, in the pattern and in the text (#4689).</summary>
  [TestCase(@"^.{2}$", "", @"^[\\x{0}-\\x{9}\\x{B}\\x{C}\\x{E}-\\x{2027}\\x{202A}-\\x{D7FF}\\x{10D800}-\\x{10DFFF}\\x{E000}-\\x{FFFF}]{2}$")]
  [TestCase(@"^[^a]", "", @"^[\\x{0}-`b-\\x{D7FF}\\x{10D800}-\\x{10DFFF}\\x{E000}-\\x{FFFF}]")]
  [TestCase(@"[\ud800-\udbff]", "", @"[\\x{10D800}-\\x{10DBFF}]")]
  [TestCase(@"\udc00", "", @"\\x{10DC00}")]
  [TestCase(@"\ud7ff\ud800\udfff\ue000", "", @"\\x{D7FF}\\x{10D800}\\x{10DFFF}\\x{E000}")]
  [TestCase(@"[\ud7ff-\ud800]a", "", @"[\\x{D7FF}\\x{10D800}]a")]
  [TestCase(@"[\udfff-\ue000]a", "", @"[\\x{10DFFF}\\x{E000}]a")]
  [TestCase(@"[^\udfff]", "", @"[\\x{0}-\\x{D7FF}\\x{10D800}-\\x{10DFFE}\\x{E000}-\\x{FFFF}]")]
  [TestCase(@"[b-d\ue001-\ue003]\udbff", "", @"[b-d\\x{E001}-\\x{E003}]\\x{10DBFF}")]
  [TestCase(@"^\u{1F600}$", "u", @"^(?:\\x{10D83D}\\x{10DE00})$")]
  public void PatternThatMatchesHalvesOfPairs_TestsATextOfThem(string pattern, string flags, string expected) {
    var text = Emit(Testing(pattern, flags));
    Assert.That(text, Does.Contain($"var plyPattern = regexp.MustCompile(\"{expected}\")").And.Contain("return plyPattern.MatchString(plySplitPairs(s))").And.Contain("func plySplitPairs(s string) string {"));
  }

  /// <summary>One package tests patterns of both kinds; the helper is there once, and only where a pattern needs it.</summary>
  [Test]
  public void TextIsSplit_OnlyForAPatternThatNeedsIt() {
    var text = Emit(new("M", [.. new[] { "^a$", "^.$", ".b", "[^b]" }.Select((pattern, index) => Function("f" + index, IrType.Bool, [_s], new IrReturn(RegexOperations.Test(R(_s), pattern, ""))))]));
    Assert.That(text.Split("MatchString(plySplitPairs(s))"), Has.Length.EqualTo(3));
    Assert.That(text.Split("MatchString(s)"), Has.Length.EqualTo(3));
    Assert.That(text.Split("func plySplitPairs("), Has.Length.EqualTo(2));
    Assert.That(Emit(Testing("[^b]+")), Does.Not.Contain("plySplitPairs"));
  }

  [TestCase("a{1000}", true)]
  [TestCase("a{1001}", false)]
  [TestCase("a{0,1000}", true)]
  [TestCase("a{0,1001}", false)]
  [TestCase("a{1000,}", true)]
  [TestCase("a{1001,}", false)]
  [TestCase("(?:a{10}b){100}", true)]
  [TestCase("(a{10}b){101}", false)]
  [TestCase("a{600}b{600}", true)]
  [TestCase("a{600}(b){600}", true)]
  [TestCase("(a{0}){1000}", true)]
  [TestCase("()\\u2028{1000}", true)]
  [TestCase("(){1001}", false)]
  [TestCase("(?:(?:a{11}){10}){10}", false)]
  [TestCase(".{1000}", true)]
  [TestCase(".{1001}", false)]
  public void Repetition_GoesUpToTheLimitOfGo(string pattern, bool written)
    => Assert.That(Problems(Testing(pattern)), written ? Is.Empty : Has.One.Contains("repeats a part more than 1000 times"));

  [Test]
  public void PatternOfTooManyStates_IsRefused()
    => Assert.That(Problems(Testing("(?:abcde){1000}")), Has.One.Contains("PLY2151").And.One.Contains("too many states"));

  [Test]
  public void EachPattern_IsCompiledOnce() {
    var tests = new[] { ("a", ""), ("a", ""), ("a", "i"), ("b", "") };
    var text = Emit(new("M", [.. tests.Select((test, index) => Function("f" + index, IrType.Bool, [_s], new IrReturn(RegexOperations.Test(R(_s), test.Item1, test.Item2))))]));
    Assert.That(text.Split("regexp.MustCompile(").Length - 1, Is.EqualTo(3));
    Assert.That(text, Does.Contain("var plyPattern2 = regexp.MustCompile(\"[Aa]\")").And.Contain("return plyPattern3.MatchString(s)"));
  }

  [Test]
  public void RefusedPattern_IsReportedOnce()
    => Assert.That(Problems(new("M", [.. new[] { "f", "g" }.Select(name => Function(name, IrType.Bool, [_s], new IrReturn(RegexOperations.Test(R(_s), "a{1001}", ""))))])), Has.Count.EqualTo(1));

  [Test]
  public void Match_IsFoundByTheHelperAndWhatItNeeds() {
    var text = Emit(GoRegexCases.Module);
    Assert.That(text, Does.Contain("return plyRegexExec(subject, pattern, start)").And.Contain("import (\n\t\"math\"\n\t\"sync\"\n\t\"unicode/utf16\"\n)"));
    foreach (var declaration in new[] { "var plyRegexes sync.Map", "func plyRegexExec(s, pattern string, start int32) []int32 {", "type plyRegex struct {", "type plyRegexStep struct {", "type plyRegexUndo struct {" })
      Assert.That(text.Split(declaration), Has.Length.EqualTo(2), declaration);
  }

  /// <summary>A pattern the program tests is still one of Go's <c>regexp</c>, and a module without a match has no helper of it.</summary>
  [Test]
  public void Test_NeedsNoMatch()
    => Assert.That(Emit(Testing("^a$")), Does.Not.Contain("plyRegex"));

  [Test]
  public void NamesOfTheHelper_AreTakenFromNoFunction() {
    var spans = GoRegexCases.Module.Functions[0];
    var text = Emit(new("M", [spans, spans with { Name = "plyRegexExec", IsPublic = false }, spans with { Name = "sync", IsPublic = false }]));
    Assert.That(text.Split("func plyRegexExec("), Has.Length.EqualTo(2));
    Assert.That(text, Does.Not.Contain("func sync("));
  }

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void Match_IsInEveryProfile(string profile)
    => Assert.That(Problems(GoRegexCases.Module, profile), Is.Empty);

}
