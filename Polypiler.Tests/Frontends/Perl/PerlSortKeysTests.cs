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
/// <c>sort keys %h</c> and <c>sort values %h</c> without a comparator (#1950): the keys, or the values,
/// in perl's default order - their text compared by code point - as a list wherever a list is taken.
/// Every expected value is what perl 5 gives.
/// </summary>
[TestFixture]
public sealed class PerlSortKeysTests {

  private static IrModule Import(string source, string returned) {
    var result = PerlFrontend.Import("sort.pl", source, new PerlImportOptions { Contracts = $"f.return: {returned}" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static object? Run(string body, string returned = "str") => IrInterpreter.Call(Import($"sub f {{ {body} }}\n1;\n", returned), "f", []);

  /// <summary>The sorted keys or values, wherever a list is taken, are perl's.</summary>
  [TestCase("my %h = (b => 2, a => 1); return join(',', sort keys %h);", "a,b", TestName = "The keys joined")]
  [TestCase("my %h = (); return '[' . join(',', sort keys %h) . ']';", "[]", TestName = "The keys of an empty hash")]
  [TestCase("my %h = (B => 1, a => 2, 10 => 3, 9 => 4); return join(',', sort keys %h);", "10,9,B,a", TestName = "The keys in code-point order")]
  [TestCase("my %h = (b => 2, a => 1); my @k = sort keys %h; return \"@k\";", "a b", TestName = "The keys assigned to an array")]
  [TestCase("my %h = (x => 3, y => 10); return join(',', sort values %h);", "10,3", TestName = "The values compared by their text")]
  [TestCase("my %h = (x => 'q', y => 'p'); return join(',', sort values %h);", "p,q", TestName = "Values that are strings")]
  [TestCase("my %h = (b => 2, a => 1); my $s = ''; foreach my $k (sort keys %h) { $s .= \"$k=$h{$k};\"; } return $s;", "a=1;b=2;", TestName = "A foreach over the keys")]
  [TestCase("my %h = (b => 2, a => 1); my $s = ''; for (sort keys %h) { $s .= $_; } return $s;", "ab", TestName = "A foreach over the keys through the topic")]
  [TestCase("my %h = (b => 2, a => 1); return join(',', map { \"$_$h{$_}\" } sort keys %h);", "a1,b2", TestName = "A map over the keys")]
  [TestCase("my %h = (bb => 2, a => 1, cc => 3); return join(',', grep { length($_) > 1 } sort keys %h);", "bb,cc", TestName = "A grep over the keys")]
  public void TheSortedKeys_ArePerls(string body, string expected)
    => Assert.That(Run(body), Is.EqualTo(expected));

  /// <summary>A number as a key is its text, which is what is stored and read.</summary>
  [Test]
  public void ANumberAsAKey_IsItsText()
    => Assert.That(Run("my %h = (10 => 1, 2.5 => 2); return $h{'10'} * 10 + $h{'2.5'};", "i32"), Is.EqualTo(12));

  /// <summary>The number of sorted keys is the number of keys.</summary>
  [TestCase("my %h = (b => 2, a => 1, c => 3); my @k = sort keys %h; return scalar(@k);", 3, TestName = "The count of the array")]
  public void TheCount_IsTheNumberOfKeys(string body, int expected)
    => Assert.That(Run(body, "i32"), Is.EqualTo(expected));

  /// <summary>Keys without sort stay refused: their order is perl's hash order.</summary>
  [TestCase("my %h = (a => 1); return join(',', keys %h);", TestName = "The keys unsorted")]
  [TestCase("my %h = (a => 1); return join(',', values %h);", TestName = "The values unsorted")]
  public void UnsortedKeys_AreRefused(string body)
    => Assert.That(PerlFrontend.Import("sort.pl", $"sub f {{ {body} }}\n1;\n").Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1741" }));

  /// <summary>A sort of what is not the keys or the values of a hash stays refused.</summary>
  [TestCase("my @a = (2, 1); return join(',', sort @a);", TestName = "A sort of an array")]
  [TestCase("my %h = (a => 1); return join(',', sort { $a cmp $b } keys %h);", TestName = "A sort with a comparator")]
  [TestCase("my @a = (1); return join(',', sort keys @a);", TestName = "The keys of an array")]
  public void OtherSorts_AreRefused(string body)
    => Assert.That(PerlFrontend.Import("sort.pl", $"sub f {{ {body} }}\n1;\n").Diagnostics, Is.Not.Empty);

  private const string Script = "my %h = (pear => 3, apple => 10, Fig => 7);\nprint join(',', sort keys %h), \"\\n\";\nprint join(',', sort values %h), \"\\n\";\nforeach my $k (sort keys %h) {\n  print \"$k=$h{$k}\\n\";\n}\n";

  /// <summary>What perl 5 writes for <see cref="Script"/>.</summary>
  private const string ScriptOutput = "Fig,apple,pear\n10,3,7\nFig=7\napple=10\npear=3\n";

  private static string Printed(string source) {
    var result = PerlFrontend.Import("script.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("main");
    return host.Output;
  }

  /// <summary>The script, interpreted, writes what perl writes.</summary>
  [Test]
  public void TheScript_WritesWhatPerlWrites() => Assert.That(Printed(Script), Is.EqualTo(ScriptOutput));

  /// <summary>The C# of the script, run, writes what perl writes.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfTheScript_WritesWhatPerlWrites() {
    var result = PerlFrontend.Import("script.pl", Script);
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
    Assert.That(output.ToString(), Is.EqualTo(ScriptOutput));
  }

  /// <summary>The JavaScript of the script, run by node, writes what perl writes.</summary>
  [Test, Category("EndToEnd")]
  public void TheJavaScriptOfTheScript_WritesWhatPerlWrites() {
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-sort-").FullName;
    try {
      var source = Path.Combine(directory, "script.pl");
      File.WriteAllText(source, Script);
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
      Assert.That((process.ExitCode, output), Is.EqualTo((0, ScriptOutput)), failure);
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
