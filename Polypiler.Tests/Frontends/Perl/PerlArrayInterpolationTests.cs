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
/// An array interpolated into a string (<c>"@a"</c>, <c>"@$r"</c>, <c>"@{$r}"</c>) is its elements joined
/// with <c>$"</c>: a single space, or the constant a script assigns to it. Every expected value is what
/// perl 5 gives.
/// </summary>
[TestFixture]
public sealed class PerlArrayInterpolationTests {

  private static IrModule Import(string source) {
    var result = PerlFrontend.Import("interpolate.pl", source, new PerlImportOptions { Contracts = "f.return: str" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static object? Run(string body) => IrInterpreter.Call(Import($"sub f {{ {body} }}\n1;\n"), "f", []);

  private static string[] Refusals(string body)
    => [.. PerlFrontend.Import("interpolate.pl", $"sub f {{ {body} }}\n1;\n").Diagnostics.Select(diagnostic => diagnostic.Code)];

  /// <summary>An array in a string gives what perl gives.</summary>
  [TestCase("my @a = (1, 2, 3); return \"@a\";", "1 2 3", TestName = "An array of integers")]
  [TestCase("my @a = (); return \"[@a]\";", "[]", TestName = "An empty array")]
  [TestCase("my @a = (7); return \"[@a]\";", "[7]", TestName = "An array of one element")]
  [TestCase("my @a = ('x', 'y'); return \"<@a>\";", "<x y>", TestName = "An array of strings")]
  [TestCase("my @a = (1.5, 2); return \"@a\";", "1.5 2", TestName = "An array of floats")]
  [TestCase("my $r = [1, 2]; return \"@$r\";", "1 2", TestName = "Through a reference")]
  [TestCase("my $r = [1, 2]; return \"@{$r}\";", "1 2", TestName = "Through a reference in braces")]
  [TestCase("my @a = (1, 2); my @b = ('c'); return \"@a-@b\";", "1 2-c", TestName = "Two arrays in one string")]
  [TestCase("my @a = (1, 2); return \"n=@a\" . '!';", "n=1 2!", TestName = "An interpolation concatenated")]
  public void AnArrayInAString_IsPerlsText(string body, string expected)
    => Assert.That(Run(body), Is.EqualTo(expected));

  /// <summary>A constant <c>$"</c> separates the elements; <c>local</c> keeps it to its block.</summary>
  [TestCase("my @a = (1, 2, 3); local $\" = ','; return \"@a\";", "1,2,3", TestName = "A local separator")]
  [TestCase("my @a = (1, 2); my $s = ''; { local $\" = '-'; $s = \"@a\"; } return $s . '|' . \"@a\";", "1-2|1 2", TestName = "A local separator ends with its block")]
  [TestCase("my @a = (1, 2); local $\" = ''; return \"@a\";", "12", TestName = "An empty separator")]
  public void AConstantSeparator_JoinsTheElements(string body, string expected)
    => Assert.That(Run(body), Is.EqualTo(expected));

  /// <summary>A separator not known when translating, or assigned without <c>local</c> in a sub, is refused.</summary>
  [TestCase("my @a = (1, 2); my $s = ','; local $\" = $s; return \"@a\";", TestName = "A separator in a variable")]
  [TestCase("my @a = (1, 2); $\" = ','; return \"@a\";", TestName = "A separator assigned without local")]
  [TestCase("my @a = (1, 2); local $\" = undef; return \"@a\";", TestName = "An undefined separator")]
  public void AnUnknownSeparator_IsRefused(string body)
    => Assert.That(Refusals(body), Is.EqualTo(new[] { "PLY1743" }));

  /// <summary>While a separator other than the space holds, a call of a sub that interpolates an array is refused: the sub would see it.</summary>
  [Test]
  public void ACallUnderALocalSeparator_IsRefusedWhereTheSubInterpolates() {
    var diagnostics = PerlFrontend.Import("interpolate.pl", "sub g { my @b = (3, 4); return \"@b\"; }\nsub f { local $\" = ','; return g(); }\n1;\n").Diagnostics;
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1743" }));
  }

  /// <summary>Under a separator other than the space, what could read it later is refused.</summary>
  [TestCase("sub g { return h(); }\nsub h { my @b = (1); return \"@b\"; }\nsub f { local $\" = ','; return g(); }\n1;\n", TestName = "A sub that calls one that interpolates")]
  [TestCase("sub g { return $\"; }\nsub f { local $\" = ','; return g(); }\n1;\n", TestName = "A sub that reads the separator")]
  [TestCase("sub g { return k(); }\nsub f { local $\" = ','; return g(); }\n1;\n", TestName = "A sub that calls what the file does not name")]
  [TestCase("sub g { my $c = sub { 1 }; return $c->(); }\nsub f { local $\" = ','; return g(); }\n1;\n", TestName = "A sub that calls through a reference")]
  [TestCase("sub f { my @a = (1); local $\" = ','; my $c = sub { return \"@a\"; }; return $c->(); }\n1;\n", TestName = "An anonymous sub that interpolates")]
  [TestCase("sub f { my $c = sub { return 'x'; }; local $\" = ','; return $c->(); }\n1;\n", TestName = "A call through a reference")]
  [TestCase("package P;\nsub new { return bless {}, shift; }\nsub n { return 'p'; }\npackage main;\nsub f { local $\" = ','; return P->new->n(); }\n1;\n", TestName = "A method call")]
  public void WhatCouldReadTheSeparator_IsRefused(string source)
    => Assert.That(PerlFrontend.Import("interpolate.pl", source).Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member("PLY1743"));

  /// <summary>Subs that call each other and interpolate nothing may be called under a separator.</summary>
  [Test]
  public void RecursiveSubsThatDoNotInterpolate_MayBeCalled() {
    var module = Import("sub g { my ($n) = @_; return $n > 0 ? h($n - 1) : 'e'; }\nsub h { my ($n) = @_; return g($n); }\nsub f { local $\" = ','; return g(2); }\n1;\n");
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo("e"));
  }

  /// <summary>An anonymous sub that reads no separator may be made under one.</summary>
  [Test]
  public void AnAnonymousSubThatDoesNotInterpolate_IsKept()
    => Assert.That(Run("my @a = (1, 2); local $\" = ','; my $c = sub { return 'c'; }; return \"@a\";"), Is.EqualTo("1,2"));

  /// <summary>A sub that interpolates no array may be called under a separator.</summary>
  [Test]
  public void ACallUnderALocalSeparator_IsKeptWhereTheSubDoesNotInterpolate() {
    var module = Import("sub g { return 'g'; }\nsub f { my @a = (1, 2); local $\" = ','; return g() . \"@a\"; }\n1;\n");
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo("g1,2"));
  }

  private const string Script = "my @a = (1, 2, 3);\nmy @s = ('x', 'y');\nmy $r = [2.5];\nprint \"[@a] <@s> (@$r)\\n\";\n{\n  local $\" = ':';\n  print \"[@a] <@s>\\n\";\n}\nprint \"@a\\n\";\n";

  /// <summary>What perl 5 writes for <see cref="Script"/>.</summary>
  private const string ScriptOutput = "[1 2 3] <x y> (2.5)\n[1:2:3] <x:y>\n1 2 3\n";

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
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-interpolate-").FullName;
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
