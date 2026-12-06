using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1905: assignments whose value is used, the logical assignment operators, a list assignment whose
/// last target takes the rest, and autoflush. Every expected output is what perl 5
/// writes for the same script.
/// </summary>
[TestFixture]
public sealed class PerlAssignmentTests {

  private static string Printed(string source) {
    var result = PerlFrontend.Import("script.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("main");
    return host.Output;
  }

  /// <summary>An assignment idiom writes what perl writes.</summary>
  [TestCase("my $n = 3;\nwhile (my $x = $n) { print $x; $n -= 1; }\nprint \"\\n\";\n", "321\n", TestName = "An assignment in a while condition")]
  [TestCase("my $n = 0;\nif ((my $t = $n + 2) > 1) { print \"t$t\\n\"; }\n", "t2\n", TestName = "An assignment in an if condition")]
  [TestCase("my $k;\nprint \"k$k\\n\" if ($k = 4);\n", "k4\n", TestName = "An assignment in a statement modifier")]
  [TestCase("my $n = 0;\nmy $v = 5 - ($n = 2);\nprint \"$v $n\\n\";\n", "3 2\n", TestName = "An assignment after a constant")]
  [TestCase("sub f { my $s; return ($s = 9) >> 1; }\nprint f(), \"\\n\";\n", "4\n", TestName = "An assignment in a return")]
  [TestCase("my $c = 0;\nuntil (($c = $c + 1) >= 3) { print \"c$c\"; }\nprint \"\\n\";\n", "c1c2\n", TestName = "An assignment in an until condition")]
  [TestCase("my $x;\nmy $y;\n$x = $y = 3;\nprint \"$x$y\\n\";\n", "33\n", TestName = "A chained assignment")]
  [TestCase("my $p = (my $q = 3) * 2;\nprint \"$p $q\\n\";\n", "6 3\n", TestName = "An assignment in an expression")]
  [TestCase("my %c;\n$c{a} ||= 5;\n$c{a} ||= 7;\nprint \"$c{a}\\n\";\n", "5\n", TestName = "||= on a hash element")]
  [TestCase("my ($h, @t) = (1, 2, 3);\nprint \"$h|\", join(' ', @t), \"\\n\";\n", "1|2 3\n", TestName = "A list assignment with a slurping array")]
  [TestCase("my ($a1, $a2, @t) = (1);\nprint defined $a2 ? 'd' : 'u', scalar(@t), \"\\n\";\n", "u0\n", TestName = "A scalar past the end is undef")]
  [TestCase("my @l = (4, 5, 6);\nmy ($f, @r) = @l;\nprint \"$f|\", join(' ', @r), \"\\n\";\n", "4|5 6\n", TestName = "An array as the list")]
  [TestCase("my @t = (9);\nmy $h;\n($h, @t) = (1, 2);\nprint \"$h|\", join(' ', @t), \"\\n\";\n", "1|2\n", TestName = "An array that exists takes the rest")]
  [TestCase("my ($n, %h) = (0, 'a', 1, 'b', 2);\nprint \"$n|$h{a}|$h{b}|\", scalar(keys %h), \"\\n\";\n", "0|1|2|2\n", TestName = "A slurping hash")]
  [TestCase("my ($n, %h) = (0);\nprint \"$n|\", scalar(keys %h), \"\\n\";\n", "0|0\n", TestName = "Nothing left for the hash")]
  [TestCase("my ($n, %h) = ('x', 'k');\nprint exists $h{k} ? 'e' : 'n', \"\\n\";\n", "e\n", TestName = "A key without its value")]
  [TestCase("my @c = (0, 2);\n$c[0] &&= 5;\n$c[1] &&= 7;\nprint \"$c[0]|$c[1]\\n\";\n", "0|7\n", TestName = "&&= assigns to a true value only")]
  [TestCase("my $u;\n$u //= 3;\n$u //= 4;\nmy $z = 0;\n$z //= 5;\nprint \"$u $z\\n\";\n", "3 0\n", TestName = "//= assigns an undefined value only")]
  [TestCase("my $s = '';\n$s ||= 'x';\nprint \"$s\\n\";\n", "x\n", TestName = "||= on a scalar")]
  [TestCase("my %c;\nprint \"[$c{q}]\\n\";\n", "[]\n", TestName = "A missing element is the empty text")]
  [TestCase("my ($h, @t) = (1);\nprint scalar(@t), \"\\n\";\n", "0\n", TestName = "Nothing left for the array")]
  [TestCase("$| = 1;\nprint \"a\\n\";\n", "a\n", TestName = "Autoflush")]
  public void AnAssignmentIdiom_WritesWhatPerlWrites(string source, string expected)
    => Assert.That(Printed(source), Is.EqualTo(expected));

  /// <summary>What the assignments do not take is refused.</summary>
  [TestCase("my %c;\n$c{a} &&= 1;\n", "PLY1702", TestName = "&&= on a hash element")]
  [TestCase("my $f = 2;\n$| = $f;\nprint \"a\\n\";\n", "PLY1702", TestName = "Autoflush that is not a constant")]
  [TestCase("sub g { return 1; }\nmy $x;\nmy $v = g() + ($x = 2);\n", "PLY1702", TestName = "An assignment after a call")]
  [TestCase("my $x = 1;\nmy $v = $x + ($x = 2);\n", "PLY1702", TestName = "An assignment after a read of its variable")]
  [TestCase("my $x = 0;\nmy $y = 1;\nmy $v = $y || ($x = 2);\n", "PLY1702", TestName = "An assignment a short-circuit may skip")]
  [TestCase("my $x = 0;\nmy $v = $x ? 1 : ($x = 2);\n", "PLY1702", TestName = "An assignment in a branch of a conditional")]
  [TestCase("my @l;\nmy $v = (@l = (1, 2)) + 1;\n", "PLY1702", TestName = "A list assignment as a value")]
  [TestCase("my $x = 0;\nif ($x) { } elsif ($x = 3) { print $x; }\n", "PLY1702", TestName = "An assignment in an elsif condition")]
  public void WhatTheAssignmentsDoNotTake_IsRefused(string source, string code)
    => Assert.That(PerlFrontend.Import("script.pl", source).Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

  /// <summary>A script of the idioms: a condition that assigns, <c>||=</c> on an element, a list whose last target takes the rest.</summary>
  private const string Idioms = "my $n = 3;\nmy $s = '';\nwhile (my $x = $n) { $s .= $x; $n -= 1; }\nmy %c;\n$c{a} ||= 5;\n$c{a} ||= 7;\n"
    + "my ($h, @t) = (1, 2, 3);\nprint \"$s|$c{a}|$h|\", join(' ', @t), \"\\n\";\n";

  /// <summary>What perl writes for <see cref="Idioms"/>.</summary>
  private const string IdiomsOutput = "321|5|1|2 3\n";

  /// <summary>The C# of the idioms, run, writes what perl writes.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfTheIdioms_WritesWhatPerlWrites() {
    var result = PerlFrontend.Import("script.pl", Idioms);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(result.Module!)[0].Content);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
    var previous = Console.Out;
    try {
      Console.SetOut(output);
      compiled.Method("main").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }
    Assert.That((Printed(Idioms), output.ToString()), Is.EqualTo((IdiomsOutput, IdiomsOutput)));
  }

  /// <summary>The JavaScript of the idioms, run by node, writes what perl writes.</summary>
  [Test, Category("EndToEnd")]
  public void TheJavaScriptOfTheIdioms_WritesWhatPerlWrites() {
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-assign-").FullName;
    try {
      var source = Path.Combine(directory, "script.pl");
      File.WriteAllText(source, Idioms);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      Assert.That(TranslateCommand.Run([source, "--from", "perl", "--to", "javascript", "--module", "cjs", "--output", Path.Combine(directory, "js")], printed, error),
        Is.Zero, error.ToString());
      var driver = Path.Combine(directory, "run.cjs");
      File.WriteAllText(driver, $"require({System.Text.Json.JsonSerializer.Serialize(printed.ToString().Trim())}).main();\n");
      var start = new ProcessStartInfo("node", [driver]) { RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var failure = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That((process.ExitCode, output), Is.EqualTo((0, IdiomsOutput)), failure);
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
