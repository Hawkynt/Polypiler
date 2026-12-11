using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1975: <c>s///</c>, <c>s///g</c> and <c>s///r</c> with a constant pattern, matched by functions of the
/// module compiled from the pattern, so that the interpreter, C# and JavaScript give perl's results.
/// Every expected value is what perl 5.42 gives for the same code.
/// </summary>
[TestFixture]
public sealed class PerlSubstitutionTests {

  /// <summary>The body of <c>f</c>, which returns a string, and what perl returns.</summary>
  private static readonly (string Name, string Body, string Expected)[] Cases = [
    ("TheFirstMatch", "my $s = 'aXbX'; my $n = ($s =~ s/X/-/); return \"$s|$n\";", "a-bX|1"),
    ("EveryMatch", "my $s = 'aXbX'; my $n = ($s =~ s/X/-/g); return \"$s|$n\";", "a-b-|2"),
    ("ACopyLeavesTheSource", "my $s = 'aXbX'; my $t = $s =~ s/X/-/gr; return \"$s|$t\";", "aXbX|a-b-"),
    ("Captures", "return '7654321' =~ s/(.{3})/$1,/gr;", "765,432,1"),
    ("Keep", "return 'a b c d' =~ s/.{3}\\K /\\n/gr;", "a b\nc d"),
    ("LookaheadAndNonBoundary", "return '1234567' =~ s/\\B(?=(\\d\\d\\d)+$)/,/gr;", "1,234,567"),
    ("NoMatch", "my $s = 'aXbX'; my $n = ($s =~ s/Z/-/); return \"$s|[$n]\";", "aXbX|[]"),
    ("EmptyMatchesWithG", "return 'ab' =~ s/x*/-/gr;", "-a-b-"),
    ("EmptyMatchAfterAMatch", "return 'baaac' =~ s/a*/-/gr;", "-b--c-"),
    ("ALazyQuantifier", "return 'aaa' =~ s/a+?/b/r;", "baa"),
    ("GroupsSwapped", "return 'hello world' =~ s/(\\w+) (\\w+)/$2 $1/r;", "world hello"),
    ("AlternationAndTheMatch", "return 'abcabc' =~ s/b|c/[$&]/gr;", "a[b][c]a[b][c]"),
    ("ACountedRange", "return 'x1y22z333' =~ s/\\d{2,3}/#/gr;", "x1y#z#"),
    ("ABracketedClass", "return 'foo.bar' =~ s/[.]/::/r;", "foo::bar"),
    ("AnAnchorWithG", "return 'aaa' =~ s/^a/b/gr;", "baa"),
    ("DollarBeforeTheLastNewline", "return \"ab\\n\" =~ s/b$/c/r;", "ac\n"),
    ("ARepeatedGroup", "return 'abab' =~ s/(?:ab)+/X/r;", "X"),
    ("ANegatedClass", "return 'a,b;c' =~ s/[^a-z]/ /gr;", "a b c"),
    ("AWordBoundary", "return 'cat dog' =~ s/\\bd/D/r;", "cat Dog"),
    ("ANegativeLookahead", "return ('xay' =~ s/a(?!y)/Q/r) . '|' . ('xaz' =~ s/a(?!y)/Q/r);", "xay|xQz"),
    ("TheLastPassOfAGroup", "return 'aaab' =~ s/(a)*b/<$1>/r;", "<a>"),
    ("WrapAtTwentyColumns", "return join(' ', map { $_ } 1 .. 30) =~ s/.{20}\\K /\\n/gr;", "1 2 3 4 5 6 7 8 9 10\n11 12 13 14 15 16 17\n18 19 20 21 22 23 24\n25 26 27 28 29 30"),
    ("AVariableInTheReplacement", "my $sep = '-'; return 'a b' =~ s/ /$sep$sep/r;", "a--b"),
    ("AnElement", "my %h = (k => 'aa'); $h{k} =~ s/a/b/g; return $h{k};", "bb"),
  ];

  private static IrModule Import(string body) {
    var result = PerlFrontend.Import("subst.pl", $"sub f {{ {body} }}\n1;\n", new PerlImportOptions { Contracts = "f.return: str\n" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Body, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_GivesWhatPerlGives));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheCSharp_GivesWhatPerlGives));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheJavaScript_OnNode_GivesWhatPerlGives));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_GivesWhatPerlGives(string body, string expected)
    => Assert.That(IrInterpreter.Call(Import(body), "f", []), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheCSharp_GivesWhatPerlGives(string body, string expected) {
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(Import(body))[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheJavaScript_OnNode_GivesWhatPerlGives(string body, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(Import(body), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-perl-subst-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "subst" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./subst{profile.Extension}\");\nprocess.stdout.write(JSON.stringify(m.f()));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That(System.Text.Json.JsonSerializer.Deserialize<string>(output), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>The Gherkin scenario: a script that wraps a joined list with s/.{60}\K /\n/gr writes what perl writes.</summary>
  [Test]
  public void AWrappedLine_IsWhatPerlPrints() {
    var result = PerlFrontend.Import("wrap.pl", "my @n = map { $_ } 1 .. 40;\nprint join(' ', @n) =~ s/.{60}\\K /\\n/gr, \"\\n\";\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("main");
    Assert.That(host.Output, Is.EqualTo("1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 22 23 24\n25 26 27 28 29 30 31 32 33 34 35 36 37 38 39 40\n"));
  }

  /// <summary>What stays outside the subset is refused by name.</summary>
  [TestCase("my $s = 'a'; $s =~ s/a/b/e; return $s;", "subst with the flag /e", TestName = "The flag e")]
  [TestCase("my $s = 'a'; $s =~ s/a/b/i; return $s;", "subst with the flag /i", TestName = "The flag i")]
  [TestCase("my $p = 'a'; my $s = 'a'; $s =~ s/$p/b/; return $s;", "pattern built at run time", TestName = "A pattern built at run time")]
  [TestCase("my $s = 'aa'; $s =~ s/(a)\\1/b/; return $s;", "backreference", TestName = "A backreference")]
  [TestCase("my $s = 'a'; $s =~ s/(?<x>a)/b/; return $s;", "named capture", TestName = "A named capture")]
  [TestCase("my $s = 'a'; $s =~ s//b/; return $s;", "empty pattern", TestName = "The empty pattern, which reuses the last match")]
  [TestCase("my $s = 'a'; $s =~ tr/a/b/; return $s;", "trans", TestName = "A transliteration")]
  public void OutsideTheSubset_IsRefused(string body, string message) {
    var result = PerlFrontend.Import("subst.pl", $"sub f {{ {body} }}\n1;\n", new PerlImportOptions { Contracts = "f.return: str\n" });
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1722" }));
    Assert.That(result.Diagnostics[0].Message, Does.Contain(message));
  }

}
