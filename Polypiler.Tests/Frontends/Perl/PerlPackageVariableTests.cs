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
/// #1945: package variables - a scalar, an array or a hash that no <c>my</c> declares, a qualified one and
/// one an <c>our</c> declares are the one entry of their package, shared by the script and its subs. Every
/// expected output is what perl 5 writes for the same script.
/// </summary>
[TestFixture]
public sealed class PerlPackageVariableTests {

  private static string Printed(string source) {
    var result = PerlFrontend.Import("script.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("main");
    return host.Output;
  }

  /// <summary>A script using package variables writes what perl writes.</summary>
  [TestCase("$num = 99; sub show { print \"$num\\n\" } show();", "99\n", TestName = "A package scalar shared with a sub")]
  [TestCase("@c = (1, 2); print scalar(@c), \"\\n\";", "2\n", TestName = "A package array")]
  [TestCase("%h = (a => 1); print \"$h{a}\\n\";", "1\n", TestName = "A package hash")]
  [TestCase("our $o = 1; print \"$o\\n\";", "1\n", TestName = "An our scalar")]
  [TestCase("$main::x = 2; print \"$x\\n\";", "2\n", TestName = "A qualified name")]
  [TestCase("$::y = 4; print \"$main::y $y\\n\";", "4 4\n", TestName = "The main package without its name")]
  [TestCase("print defined($z) ? 1 : 0, \"\\n\";", "0\n", TestName = "A read before any assignment is undef")]
  [TestCase("$v = 1; { my $v = 2; } print \"$v\\n\";", "1\n", TestName = "A lexical shadows the package variable")]
  [TestCase("package A; $x = 1; package main; $x = 2; print \"$A::x $x\\n\";", "1 2\n", TestName = "Two packages")]
  [TestCase("$n = 0; sub inc { $n++; 1 } inc(); inc(); print \"$n\\n\";", "2\n", TestName = "A sub that changes it")]
  [TestCase("@q = (3, 1); push @q, 5; print join(',', @q), \"\\n\";", "3,1,5\n", TestName = "An array pushed to")]
  [TestCase("package C; our $k = 5; sub k { return $k } package main; print C::k(), \" $C::k\\n\";", "5 5\n", TestName = "An our of another package read from main")]
  [TestCase("$s = 'a'; $s .= 'b'; print \"$s\\n\";", "ab\n", TestName = "A scalar appended to")]
  [TestCase("%h = (a => 1); $h{b} = 2; print join(',', map { \"$_=$h{$_}\" } sort keys %h), \"\\n\";", "a=1,b=2\n", TestName = "A hash stored to")]
  [TestCase("package Foo; %h = (a => 1); package main; my %e = %Foo::h; print \"$e{a}\\n\";", "1\n", TestName = "A hash of another package copied")]
  [TestCase("our $o; sub f { $o = 1; } f(); print \"$o\\n\";", "1\n", TestName = "An our assigned in a sub")]
  [TestCase("$Foo::x = 'q'; sub g { $Foo::x .= 'a'; 1 } g(); print \"$Foo::x\\n\";", "qa\n", TestName = "A qualified scalar appended to in a sub")]
  [TestCase("sub f { our @l = (1, 'x'); our %m = (k => 2); 1 } f(); print \"@l $m{k}\\n\";", "1 x 2\n", TestName = "Our arrays and hashes assigned in a sub")]
  [TestCase("($p, $q) = (1, 2); print \"$p$q\\n\";", "12\n", TestName = "A list assignment of package scalars")]
  [TestCase("my @l = (3, 4); @p = (@l, 5); @q = (@p); @r = map { $_ * 2 } @l; print \"@p|@q|@r\\n\";", "3 4 5|3 4 5|6 8\n", TestName = "Arrays spread into a package array")]
  public void AScriptWithPackageVariables_WritesWhatPerlWrites(string source, string expected)
    => Assert.That(Printed(source), Is.EqualTo(expected));

  /// <summary>What perl keeps out of a package variable's reach stays refused.</summary>
  [TestCase("local $x = 1; print \"$x\\n\";", TestName = "A local of a package variable")]
  [TestCase("${\"x\"} = 1; print \"x\\n\";", TestName = "A symbolic reference")]
  public void DynamicScopeAndSymbolicReferences_AreRefused(string source)
    => Assert.That(PerlFrontend.Import("script.pl", source).Diagnostics, Is.Not.Empty);

  /// <summary>Both parsers bind each name to the one entry of its package, sigil and name, and leave perl's special variables unbound.</summary>
  [Test]
  public void TheParsers_BindEachNameToItsPackageEntry() {
    const string source = "$x = 1; $main::x = 2; $::x = 3; @x = (); package A; $x = 4; $A::x = 5; $_ = 6; @ARGV = (); $VERSION = 1; my $n = keys %main::; &f;";
    foreach (var document in new[] { Core.Frontends.Perl.Syntax.PerlGrammarParser.Parse("p.pl", source), Core.Frontends.Perl.Syntax.PerlLrParser.ParseWithConstants("p.pl", source).Document }) {
      var variables = Core.Frontends.Perl.Ast.PerlWalk.Descendants(document).OfType<Core.Frontends.Perl.Ast.PerlVariable>().ToList();
      var lexicals = variables.Select(variable => variable.Lexical).ToList();
      Assert.Multiple(() => {
        Assert.That(lexicals.Take(3).Distinct().Count(), Is.EqualTo(1), "$x, $main::x and $::x");
        Assert.That(lexicals[0], Has.Property("Kind").EqualTo(Core.Frontends.Perl.Ast.PerlDeclarator.Package).And.Property("Package").EqualTo("main").And.Property("Name").EqualTo("x"));
        Assert.That(lexicals[3], Is.Not.SameAs(lexicals[0]), "@x");
        Assert.That(lexicals[4], Is.SameAs(lexicals[5]).And.Not.SameAs(lexicals[0]), "$x in A and $A::x");
        Assert.That(lexicals[4]!.Package, Is.EqualTo("A"));
        Assert.That(lexicals.Skip(6).Take(3), Is.All.Null, "$_, @ARGV and $VERSION");
        Assert.That(lexicals[^1], Is.Null, "the stash %main::");
        Assert.That(document.Program.Pad.OfType<Core.Frontends.Perl.Ast.PerlLexical>().Select(lexical => lexical.PadName), Is.EqualTo(new[] { "$n" }), "no pad lists an entry");
      });
    }
  }

  /// <summary>The global of a package other than main carries the package in its name.</summary>
  [Test]
  public void TheGlobalOfAnotherPackage_IsNamedByIt() {
    var result = PerlFrontend.Import("script.pl", "package A::B; $x = 1; package main; $x = 2; @x = (3); print \"$A::B::x $x @x\\n\";");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(result.Module!.Globals.Select(global => global.Name), Is.EquivalentTo(new[] { "A_B_x", "x", "x_2" }));
  }

  private const string Script = "$count = 0;\n@seen = ();\n%by = ();\nsub add { my ($w) = @_; $count++; push @seen, $w; $by{$w} = $count; }\nadd('b'); add('a');\npackage Other;\nour $label = 'n';\npackage main;\nprint \"$count @seen $by{a} $Other::label\\n\";\n";

  /// <summary>What perl 5 writes for <see cref="Script"/>.</summary>
  private const string ScriptOutput = "2 b a 2 n\n";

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
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-package-").FullName;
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
