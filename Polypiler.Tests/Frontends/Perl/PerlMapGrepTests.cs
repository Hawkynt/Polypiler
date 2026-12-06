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
/// #1906: <c>map</c> and <c>grep</c>, in the block and the expression form, in list and scalar context.
/// Every expected output is what perl 5 writes for the same script.
/// </summary>
[TestFixture]
public sealed class PerlMapGrepTests {

  private static string Printed(string source) {
    var result = PerlFrontend.Import("script.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("main");
    return host.Output;
  }

  /// <summary>A map or a grep gives the list perl gives.</summary>
  [TestCase("my @a = map { $_ * 2 } 1 .. 3; print join(' ', @a), \"\\n\";", "2 4 6\n", TestName = "A block over a range")]
  [TestCase("my %h = map { $_ => 1 } qw(a b); print \"$h{a}$h{b}\", scalar(keys %h), \"\\n\";", "112\n", TestName = "Pairs into a hash")]
  [TestCase("my %h = map { $_ => length($_) } qw(a bb); print \"$h{a}$h{bb}\\n\";", "12\n", TestName = "The values of the pairs")]
  [TestCase("my @b = map { ($_, $_) } 1, 2; print join(' ', @b), \"\\n\";", "1 1 2 2\n", TestName = "Several values per element")]
  [TestCase("my @d = map { $_ > 1 ? () : $_ } 1 .. 3; print join(' ', @d), \"\\n\";", "1\n", TestName = "No value for some elements")]
  [TestCase("my @c = map $_ + 1, 1, 2; print join(' ', @c), \"\\n\";", "2 3\n", TestName = "The expression form")]
  [TestCase("my $n = map { $_ } 1 .. 4; print \"$n\\n\";", "4\n", TestName = "The count in scalar context")]
  [TestCase("my @e = (10, 20); map { $_++ } @e; print join(' ', @e), \"\\n\";", "11 21\n", TestName = "A write to $_ writes the array")]
  [TestCase("my @a = (2, 4); grep { $_ *= 2 } @a; print join(' ', @a), \"\\n\";", "4 8\n", TestName = "A write to $_ in grep writes the array")]
  [TestCase("my @g = grep { $_ % 2 } 1 .. 5; print join(' ', @g), \"\\n\";", "1 3 5\n", TestName = "A grep")]
  [TestCase("my @z = map { $_ } (); print scalar(@z), \"\\n\";", "0\n", TestName = "An empty list")]
  [TestCase("my @a = map { $_ } 5 .. 4; print scalar(@a), \"\\n\";", "0\n", TestName = "An empty range")]
  [TestCase("my @s = map { my $t = $_ * $_; $t + 1 } 1 .. 3; print join(' ', @s), \"\\n\";", "2 5 10\n", TestName = "A block of several statements")]
  [TestCase("my @a = (3, 1, 2); my $k = grep { $_ > 1 } @a; print \"$k\\n\";", "2\n", TestName = "The count of a grep")]
  [TestCase("my @a = (1, 2, 3); my @g = grep $_ != 2, @a; print join(' ', @g), \"\\n\";", "1 3\n", TestName = "The expression form of grep")]
  [TestCase("my @a = (1, 2, 3); my @m = map { $_ * 10 } grep { $_ & 1 } @a; print join(' ', @m), \"\\n\";", "10 30\n", TestName = "A map of a grep")]
  [TestCase("my @a = (1, 2); print join(\",\", map { \"<$_>\" } @a), \"\\n\";", "<1>,<2>\n", TestName = "A map joined")]
  [TestCase("my $s = 0; my @a = (1, 2, 3); my @r = map { $s += $_; $s } @a; print join(' ', @r), \" $s\\n\";", "1 3 6 6\n", TestName = "A block that writes a variable outside it")]
  [TestCase("my @a = (1, 2); my @b = map { $_, 'x' } @a; print join(' ', @b), \"\\n\";", "1 x 2 x\n", TestName = "Values of several kinds")]
  [TestCase("my $x = 7; my @a = map { $x } 1 .. 2; print join(' ', @a), \"\\n\";", "7 7\n", TestName = "A value that is not the element")]
  [TestCase("my @a = (1, 2); my @b = (map { $_ * 2 } @a, 5); print join(' ', @b), \"\\n\";", "2 4 10\n", TestName = "A list of an array and a value")]
  [TestCase("for my $v (map { $_ * 3 } 1 .. 2) { print $v; } print \"\\n\";", "36\n", TestName = "A foreach over a map")]
  [TestCase("my @a = (1, 2, 3); my @b = map { $_ % 2 ? $_ : 'e' } @a; print join(' ', @b), \"\\n\";", "1 e 3\n", TestName = "A conditional of two kinds")]
  [TestCase("my @a = (1.5, 2); my @b = map { $_ * 2 } @a; print join(' ', @b), \"\\n\";", "3 4\n", TestName = "Floats")]
  [TestCase("my @a = (1, 2); my @b = map { [$_] } @a; print scalar(@b), \"\\n\";", "2\n", TestName = "A reference per element")]
  [TestCase("my @w = map { $_ } qw(x y), 'z'; print join(' ', @w), \"\\n\";", "x y z\n", TestName = "A word list and a value")]
  [TestCase("my @a = (1, 2); my @b = map { @a } 1 .. 2; print join(' ', @b), \"\\n\";", "1 2 1 2\n", TestName = "An array as the value")]
  [TestCase("my @a = grep { $_ } map { $_ - 1 } 1 .. 3; print join(' ', @a), \"\\n\";", "1 2\n", TestName = "A grep of a map")]
  [TestCase("my $n = 0; for my $i (1 .. 2) { $n += grep { $_ > $i } 1 .. 3; } print \"$n\\n\";", "3\n", TestName = "A grep in a loop")]
  [TestCase("my @a = map { my $v = $_; for my $j (1 .. 2) { $v *= 2; } $v } 1 .. 2; print join(' ', @a), \"\\n\";", "4 8\n", TestName = "A loop in the block")]
  [TestCase("my $r = [1, 2]; map { $_ *= 3 } @$r; print join(' ', @$r), \"\\n\";", "3 6\n", TestName = "A write to $_ writes the array a reference holds")]
  [TestCase("my $r = [1, 2]; my @b = map { @$r } 1; print join(' ', @b), \"\\n\";", "1 2\n", TestName = "The array a reference holds as the value")]
  [TestCase("my $c = 1; my $n = $c ? 3 : 'a'; my @a = map { $_ } 1 .. $n; print join(' ', @a), \"\\n\";", "1 2 3\n", TestName = "A range to a scalar of any kind")]
  [TestCase("my @a = map { $_ } 5000000000 .. 5000000001; print join(' ', @a), \"\\n\";", "5000000000 5000000001\n", TestName = "A range of 64-bit integers")]
  [TestCase("my @a = map { 1 ? $_ : () } 1 .. 2; print join(' ', @a), \"\\n\";", "1 2\n", TestName = "A conditional of a constant")]
  [TestCase("my @a = map { qw(a b) } 1; print join(' ', @a), \"\\n\";", "a b\n", TestName = "A word list as the value")]
  [TestCase("my @a = map { $_ *= 2; $_ } 1 .. 2; print join(' ', @a), \"\\n\";", "2 4\n", TestName = "A write to $_ of a range")]
  [TestCase("my @a = (0, 2); if (grep { $_ } @a) { print \"y\\n\"; }", "y\n", TestName = "A grep as a condition")]
  [TestCase("my @a = (1, 2); my $t = 0; $t += $_ for map { $_ * 2 } @a; print \"$t\\n\";", "6\n", TestName = "A statement for over a map")]
  [TestCase("my %h; $h{z} = 1; %h = map { $_ => 2 } qw(a); print join(',', $h{a}, exists $h{z} ? 1 : 0), \"\\n\";", "2,0\n", TestName = "A hash that exists is replaced")]
  [TestCase("my %h; $h{z} = 1; %h = map { $_ } 1 .. 2; print join(',', $h{1}, exists $h{z} ? 1 : 0), \"\\n\";", "2,0\n", TestName = "Values of a narrower type into a hash that exists")]
  [TestCase("my %h = map { $_ } qw(a); print exists $h{a} ? 'e' : 'n', \"\\n\";", "e\n", TestName = "A key without its value")]
  [TestCase("my @a = map { $_ } (1, 2), 3; print join(' ', @a), \"\\n\";", "1 2 3\n", TestName = "A list in the list")]
  [TestCase("my @x = grep { ; } 1 .. 2; print scalar(@x), \"\\n\";", "0\n", TestName = "An empty block")]
  public void AMapOrGrep_GivesPerlsList(string source, string expected)
    => Assert.That(Printed(source), Is.EqualTo(expected));

  /// <summary>What map and grep do not take is refused.</summary>
  [TestCase("sub f { return map { return 1 } @_; }\nprint f(1);\n", "PLY1710", TestName = "A return in the block")]
  [TestCase("for my $i (1 .. 2) { my @a = map { next if $_; $_ } 1 .. 2; }\n", "PLY1711", TestName = "A next out of the block")]
  [TestCase("my $x = 1; my @a = map { $_ = 5; $_ } $x;\n", "PLY1720", TestName = "A write to $_ of a scalar")]
  [TestCase("my @a = map { if ($_) { 1 } } 1 .. 2;\n", "PLY1710", TestName = "A block that ends in a statement")]
  [TestCase("my %h = (b => 2, map { $_ => 1 } qw(a));\n", "PLY1741", TestName = "A map among other items of a hash")]
  [TestCase("my @a = map { $_ } 1 .. 2.5;\n", "PLY1710", TestName = "A range of floats")]
  public void WhatMapAndGrepDoNotTake_IsRefused(string source, string code)
    => Assert.That(PerlFrontend.Import("script.pl", source).Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

  /// <summary>A script of the idioms: a block over a range, pairs into a hash, several values per element, a grep.</summary>
  private const string Idioms = "my @a = map { $_ * 2 } 1 .. 3;\nmy %h = map { $_ => 1 } qw(a b);\nmy @b = map { ($_, $_) } 1, 2;\n"
    + "my @g = grep { $_ % 2 } 1 .. 5;\nprint join(' ', @a), '|', $h{a}, $h{b}, scalar(keys %h), '|', join(' ', @b), '|', join(' ', @g), \"\\n\";\n";

  /// <summary>What perl writes for <see cref="Idioms"/>.</summary>
  private const string IdiomsOutput = "2 4 6|112|1 1 2 2|1 3 5\n";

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
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-map-").FullName;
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
