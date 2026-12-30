using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1903: a <c>my</c> variable of a script's top level that a sub uses is a global of the module, which
/// keeps its value from one call to the next. Every expected output is what perl 5 writes for the same
/// script.
/// </summary>
[TestFixture]
public sealed class PerlModuleStateTests {

  private static IrModule Import(string source) {
    var result = PerlFrontend.Import("script.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static string Printed(string source) {
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(Import(source), host).Call("main");
    return host.Output;
  }

  private const string Counter = "my $n = 0;\nsub inc { $n += 1; return; }\ninc() for 1 .. 3;\nprint \"$n\\n\";\n";
  private const string Table = "my @t = (1, 2, 3);\nsub at { return $t[$_[0]]; }\nprint at(1), \"\\n\";\n";
  private const string Cache = "my %c;\nsub f { $c{$_[0]} = $_[0] * 2; return; }\nf(2);\nf(2);\nf(3);\nprint scalar(keys %c), \"\\n\";\n";

  /// <summary>A script whose subs use its top-level variables writes what perl writes.</summary>
  [TestCase(Counter, "3\n", TestName = "A counter")]
  [TestCase(Table, "2\n", TestName = "An array as a table")]
  [TestCase(Cache, "2\n", TestName = "A hash as a cache")]
  [TestCase("my $n = 0;\nsub inc { $n++; return; }\ninc() for 1 .. 3;\nprint \"$n\\n\";\n", "3\n", TestName = "An increment")]
  [TestCase("print g();\nmy $v = 5;\nsub g { return defined $v ? 1 : 0; }\nprint g(), \"\\n\";\n", "01\n", TestName = "A sub called before the declaration runs sees undef")]
  [TestCase("f();\nmy $v;\nsub f { $v = 2; return; }\nprint defined $v ? 'd' : 'u', \"\\n\";\n", "d\n", TestName = "A my without a value keeps what a sub stored")]
  [TestCase("f();\nmy @l;\nsub f { push @l, 3; return; }\nf();\nprint scalar(@l), \"\\n\";\n", "2\n", TestName = "An array declared without a value keeps its elements")]
  [TestCase("my %h = (a => 1);\nsub f { $h{b} = 2; return; }\nf();\n%h = (c => 3);\nprint scalar(keys %h), \"\\n\";\n", "1\n", TestName = "A list assigned to the hash replaces it")]
  [TestCase("my %h = (a => 1);\nsub f { return $h{a}; }\nmy %k = (x => 1);\n%k = (y => 2, z => 3);\nprint f(), scalar(keys %k), \"\\n\";\n", "12\n", TestName = "A hash no sub uses stays a local")]
  [TestCase("my $s = 0;\nmy $add = sub { $s += $_[0]; };\n$add->(4);\n$add->(1);\nprint \"$s\\n\";\n", "5\n", TestName = "An anonymous sub")]
  [TestCase("my @l = (5, 6);\nmy $total = 0;\nmy $sum = sub { $total += $_ for @l; };\n$sum->();\nprint \"$total\\n\";\n", "11\n", TestName = "An anonymous sub reads an array")]
  [TestCase("my $s = 1;\nsub mk { my $m = shift; my $f = sub { return $s + $m; }; return $f->(); }\nprint mk(4), \"\\n\";\n", "5\n", TestName = "An anonymous sub in a sub captures the sub's local and reads the state")]
  [TestCase("my $count = 0;\nsub count { $count += 2; return $count; }\ncount();\nprint count(), \"\\n\";\n", "4\n", TestName = "A sub named like the variable")]
  [TestCase("my $n = 0;\nsub f { { $n += 2; } return; }\nf();\nprint \"$n\\n\";\n", "2\n", TestName = "A block in the sub")]
  [TestCase("my ($x, $y) = (1, 'b');\nsub f { return \"$x$y\"; }\nprint f(), \"\\n\";\n", "1b\n", TestName = "Two variables declared together")]
  [TestCase("my $u = 2;\nmy $v = $u * 3;\nsub f { return $v; }\nprint f(), \"\\n\";\n", "6\n", TestName = "A value computed from a local of main")]
  public void AScriptWithState_WritesWhatPerlWrites(string source, string expected)
    => Assert.That(Printed(source), Is.EqualTo(expected));

  /// <summary>The variables subs use are globals, under their own names; those no sub uses stay locals of <c>main</c>.</summary>
  [Test]
  public void TheVariablesSubsUse_AreGlobals() {
    var module = Import("my $n = 0;\nmy $x = 1;\nsub n { $n += $_[0]; return; }\nn($x);\nprint \"$n\\n\";\n");
    var main = module.Functions.Single(function => function.Name == "main");
    Assert.That((module.Globals.Select(global => global.Name), main.Locals.Select(local => local.Name)),
      Is.EqualTo((new[] { "n_2" }, new[] { "x" })));
  }

  /// <summary>The C# of a script with state, run, writes what perl writes.</summary>
  [TestCase(Counter, "3\n")]
  [TestCase(Table, "2\n")]
  [TestCase(Cache, "2\n")]
  [NonParallelizable]
  public void TheCSharpOfAScriptWithState_WritesWhatPerlWrites(string source, string expected) {
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(Import(source))[0].Content);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
    var previous = Console.Out;
    try {
      Console.SetOut(output);
      compiled.Method("main").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }
    Assert.That(output.ToString(), Is.EqualTo(expected));
  }

  /// <summary>The JavaScript of a script with state declares the variable once, at the module's level, and <c>main</c> assigns it.</summary>
  [Test]
  public void TheJavaScriptOfAScriptWithState_DeclaresTheVariableOnce() {
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-state-").FullName;
    try {
      var source = Path.Combine(directory, "script.pl");
      File.WriteAllText(source, Counter);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      Assert.That(TranslateCommand.Run([source, "--from", "perl", "--to", "javascript", "--output", Path.Combine(directory, "js")], printed, error), Is.Zero, error.ToString());
      var text = File.ReadAllText(printed.ToString().Trim());
      Assert.That((Regex.Matches(text, @"^let n\$g = ", RegexOptions.Multiline).Count, Regex.Matches(text, @"^\s+n\$g = \[20, BigInt\(0\)\];", RegexOptions.Multiline).Count), Is.EqualTo((1, 1)), text);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>What stays outside the module's state is refused as before.</summary>
  [TestCase("{ my $h = 1; sub h { return $h; } }\nprint h(), \"\\n\";\n", "PLY1702", TestName = "A lexical of a nested block")]
  [TestCase("my @a = (1 .. 3);\nsub f { return $a[1]; }\nprint f(), \"\\n\";\n", "PLY1720", TestName = "An array the declaration types as a fixed array")]
  [TestCase("my $r = [1, 2];\nsub f { return $r->[1]; }\nprint f(), \"\\n\";\n", "PLY1702", TestName = "A reference")]
  [TestCase("$, = ' ';\nmy $n = 1;\nsub f { return $n; }\nprint f(), \"\\n\";\n", "PLY1702", TestName = "A declaration after a refused statement")]
  public void OutsideTheState_IsRefused(string source, string code)
    => Assert.That(PerlFrontend.Import("script.pl", source).Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

}
