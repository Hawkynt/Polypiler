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
/// #1907: <c>shift</c> and <c>pop</c> give the element they remove - of an array, or of <c>@_</c>
/// anywhere in a sub - and <c>push</c> and <c>unshift</c> add every value and give the new count.
/// Every expected output is what perl 5 writes for the same script.
/// </summary>
[TestFixture]
public sealed class PerlShiftPopTests {

  private static string Printed(string source) {
    var result = PerlFrontend.Import("script.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("main");
    return host.Output;
  }

  /// <summary>shift, pop, push and unshift give perl's values.</summary>
  [TestCase("sub f { my $x = shift; my $y = shift; return $x + $y } print f(2,3), \"\\n\";", "5\n", TestName = "Two shifts of the arguments")]
  [TestCase("sub h { my $c = shift; my %o = @_; return $c . $o{k} } print h(\"x\", k => 7), \"\\n\";", "x7\n", TestName = "A shift, then the rest as a hash")]
  [TestCase("sub g { my ($a) = shift; return $a * 2 } print g(4), \"\\n\";", "8\n", TestName = "The list form")]
  [TestCase("my @l = (1,2,3); my $s = shift @l; print \"$s \", join(' ', @l), \"\\n\";", "1 2 3\n", TestName = "A shift of an array as a value")]
  [TestCase("my @l = (2,3); my $p = pop @l; print \"$p \", join(' ', @l), \"\\n\";", "3 2\n", TestName = "A pop as a value")]
  [TestCase("my @e; my $u = shift @e; print defined $u ? \"d\" : \"u\", \"\\n\";", "u\n", TestName = "A shift of an empty array is undef")]
  [TestCase("my @l = (2); print scalar(unshift(@l, 0, 9)), \" \", join(' ', @l), \"\\n\";", "3 0 9 2\n", TestName = "The value of unshift")]
  [TestCase("my $sum = 0; my $acc = sub { $sum += shift }; $acc->(2); print $acc->(3), \"\\n\";", "5\n", TestName = "A shift in an anonymous sub")]
  [TestCase("my $f = sub { my $a = shift; my $b = shift; return $a * $b }; print $f->(6, 7), \"\\n\";", "42\n", TestName = "Shifts of an anonymous sub's arguments")]
  [TestCase("sub k { my $n = shift; my $t = 0; while (defined(my $v = shift)) { $t += $v } return $n + $t } print k(1, 2, 3), \"\\n\";", "6\n", TestName = "A shift in a loop condition")]
  [TestCase("my @w = ('a', 'b'); my $x = shift @w; print \"$x \", scalar(@w), \"\\n\";", "a 1\n", TestName = "A shift of an array of strings")]
  [TestCase("my @q = ([1], [2]); my $r = shift @q; print $r->[0], scalar(@q), \"\\n\";", "11\n", TestName = "A shift of an array of references")]
  [TestCase("my @l = (1); push @l, 2, 3; print join(' ', @l), \"\\n\";", "1 2 3\n", TestName = "A push of several values")]
  [TestCase("my @l = (1); my $n = push @l, 5; print \"$n\\n\";", "2\n", TestName = "The value of push")]
  [TestCase("sub m2 { my $s = 0; $s += shift for 1 .. 2; return $s } print m2(4, 5), \"\\n\";", "9\n", TestName = "A shift in a statement modifier")]
  [TestCase("sub p2 { my $last = pop; return $last } print p2(7, 8), \"\\n\";", "8\n", TestName = "A pop of the arguments")]
  [TestCase("my @e = (); shift @e; print scalar(@e), \"\\n\";", "0\n", TestName = "A shift of an empty array as a statement")]
  [TestCase("my @q = ([1]); shift @q; my $r = shift @q; print defined $r ? \"d\" : \"u\", \"\\n\";", "u\n", TestName = "An empty array of references")]
  [TestCase("my @w = ('a'); pop @w; my $x = pop @w; print defined $x ? \"d\" : \"u\", \"\\n\";", "u\n", TestName = "A pop of an empty array of strings")]
  [TestCase("my @l = (5); my @m = (6, 7); push @l, @m; unshift @l, @m; print join(' ', @l), \"\\n\";", "6 7 5 6 7\n", TestName = "An array pushed and unshifted")]
  [TestCase("my @l = (1); unshift @l, 0; print join(' ', @l), \"\\n\";", "0 1\n", TestName = "An unshift of one value")]
  [TestCase("my %h = (); my @p = (1, 10, 2, 20); %h = @p; print $h{1} + $h{2}, \"\\n\";", "30\n", TestName = "An array assigned to a hash")]
  [TestCase("my $h = { a => 1 }; my @l = ($h); my $x = shift @l; print $x->{a}, \"\\n\";", "1\n", TestName = "A shift of an array of records")]
  [TestCase("sub f { my $x = 2; $x = 5 } print f(), \"\\n\";", "5\n", TestName = "An assignment as the last statement is the value")]
  [TestCase("my $r = [3, 4]; my %h = @$r; print $h{3}, \"\\n\";", "4\n", TestName = "The array a reference holds assigned to a hash")]
  public void ShiftAndPop_GivePerlsValues(string source, string expected)
    => Assert.That(Printed(source), Is.EqualTo(expected));

  /// <summary>What shift and pop do not take is refused.</summary>
  [TestCase("my $a = shift;\n", "PLY1720", TestName = "A shift at the top level")]
  public void WhatShiftAndPopDoNotTake_IsRefused(string source, string code)
    => Assert.That(PerlFrontend.Import("script.pl", source).Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

  /// <summary>A script of the idioms: shifts of the arguments, a shift and the rest as a hash, a shift of an array.</summary>
  private const string Idioms = "sub f { my $x = shift; my $y = shift; return $x + $y }\nsub h { my $c = shift; my %o = @_; return $c . $o{k} }\n"
    + "my @l = (1, 2, 3);\nmy $s = shift @l;\nprint f(2, 3), '|', h('x', k => 7), '|', $s, ' ', join(' ', @l), \"\\n\";\n";

  /// <summary>What perl writes for <see cref="Idioms"/>.</summary>
  private const string IdiomsOutput = "5|x7|1 2 3\n";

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
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-shift-").FullName;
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
