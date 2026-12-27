using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A test of a regular expression in Go (#2994): which patterns Go's <c>regexp</c>, which matches code
/// points, decides as ECMA-262 does on code units, and how they are written. What they match is run by the
/// Go layer (<c>be-go-strings.feature</c>).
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

  [TestCase(@"^.{2}$")]
  [TestCase(@"^[^a]")]
  [TestCase(@"[\ud800-\udbff]")]
  [TestCase(@"\udc00")]
  [TestCase(@"[^\udfff]")]
  public void PatternThatCanMatchHalfAPair_IsRefused(string pattern)
    => Assert.That(Problems(Testing(pattern)), Has.One.Contains("PLY2151").And.One.Contains("half of a surrogate pair"));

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
    => Assert.That(Problems(new("M", [.. new[] { "f", "g" }.Select(name => Function(name, IrType.Bool, [_s], new IrReturn(RegexOperations.Test(R(_s), "^.$", ""))))])), Has.Count.EqualTo(1));

}
