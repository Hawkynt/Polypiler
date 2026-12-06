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
/// The functions of ntheory (Math::Prime::Util) that scripts import most (#1966): <c>is_prime</c>,
/// <c>primes</c>, <c>divisors</c>, <c>factor</c> and <c>divisor_sum</c>, as functions of the module.
/// Every expected value and message is what perl 5.42 with Math::Prime::Util 0.75 gives.
/// </summary>
[TestFixture]
public sealed class PerlNumberTheoryTests {

  private const string Use = "use ntheory qw(is_prime primes divisors factor divisor_sum);\n";

  private static IrModule Import(string source, string returned) {
    var result = PerlFrontend.Import("nt.pl", source, new PerlImportOptions { Contracts = $"f.return: {returned}" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static object? Run(string body, string returned = "str", string use = Use)
    => IrInterpreter.Call(Import($"{use}sub f {{ {body} }}\n1;\n", returned), "f", []);

  /// <summary><c>is_prime</c> is 2 for a prime and 0 for anything else, below 2^64 never 1.</summary>
  [TestCase("join(',', grep { is_prime($_) } 1 .. 20)", "2,3,5,7,11,13,17,19", TestName = "The primes to 20")]
  [TestCase("join(',', grep { is_prime $_ } 1 .. 10)", "2,3,5,7", TestName = "A call without parentheses takes one argument")]
  [TestCase("join(',', map { is_prime($_) } (-7, 0, 1, 2, 3, 4))", "0,0,0,2,2,0", TestName = "Below two, two, three and four")]
  [TestCase("join(',', map { is_prime($_) } (37, 41, 1681, 1679, 1693))", "2,2,0,0,2", TestName = "Around the end of the trial division")]
  [TestCase("join(',', map { is_prime($_) } (561, 2147483647, 3215031751))", "0,2,0", TestName = "A Carmichael number, a 32-bit prime and a strong pseudoprime to 2, 3, 5 and 7")]
  [TestCase("join(',', map { is_prime($_) } (4294967291, 4294967297, 1000000000039, 3825123056546413051, 9223372036854775783))", "2,0,2,0,2",
    TestName = "Above 2^32 with the seven bases", Category = "Slow")]
  [TestCase("join(',', map { is_prime($_) } ('13', '+13', '-13', '007', '-0', 13.0, 1e3))", "2,2,0,2,0,2,0", TestName = "Strings and floats of integers")]
  [TestCase("is_prime('-9223372036854775809')", "0", TestName = "A negative integer beyond 64 bits")]
  public void IsPrime_IsNtheorys(string expression, string expected)
    => Assert.That(Run(expression.StartsWith("my", StringComparison.Ordinal) ? expression : $"return join(',', {expression});"), Is.EqualTo(expected));

  /// <summary><c>primes</c> is a reference to a new array of the primes in a range, ascending.</summary>
  [TestCase("join(',', @{primes(30)})", "2,3,5,7,11,13,17,19,23,29", TestName = "The primes to a bound")]
  [TestCase("join(',', @{primes(10, 30)})", "11,13,17,19,23,29", TestName = "The primes in a range")]
  [TestCase("join(',', @{primes(2, 2)})", "2", TestName = "A range of one prime")]
  [TestCase("join(',', @{primes(0, 3)})", "2,3", TestName = "A range from zero")]
  [TestCase("'[' . join(',', @{primes(1)}) . ']'", "[]", TestName = "No prime below two")]
  [TestCase("'[' . join(',', @{primes(30, 10)}) . ']'", "[]", TestName = "An empty range")]
  [TestCase("join(',', @{primes(17179869084, 17179869184)})", "17179869107,17179869143", TestName = "A range to the last end the sieve takes", Category = "Slow")]
  [TestCase("join(',', @{primes(17179869185, 17179869284)})", "17179869209,17179869263,17179869269", TestName = "A range past the sieve", Category = "Slow")]
  [TestCase("join(',', @{primes(65530, 65550)})", "65537,65539,65543", TestName = "A range across 2^16")]
  [TestCase("scalar(@{primes(70000)})", "6935", TestName = "A range of two segments", Category = "Slow")]
  [TestCase("join(',', @{primes(9223372036854775780, 9223372036854775807)})", "9223372036854775783", TestName = "A range to the largest integer", Category = "Slow")]
  [TestCase("my $p = primes(20); return join(',', @$p);", "2,3,5,7,11,13,17,19", TestName = "The reference in a scalar")]
  [TestCase("my $s = ''; for my $p (@{primes(10)}) { $s .= $p; } return $s;", "2357", TestName = "A foreach over the primes")]
  public void Primes_AreNtheorys(string expression, string expected)
    => Assert.That(Run(expression.StartsWith("my", StringComparison.Ordinal) ? expression : $"return join(',', {expression});"), Is.EqualTo(expected));

  /// <summary><c>divisors</c> and <c>factor</c> give their list in list context.</summary>
  [TestCase("join(',', divisors(12))", "1,2,3,4,6,12", TestName = "The divisors of 12")]
  [TestCase("join(',', divisors(1))", "1", TestName = "The divisors of 1")]
  [TestCase("'[' . join(',', divisors(0)) . ']'", "[]", TestName = "The divisors of 0")]
  [TestCase("'[' . join(',', divisors('-0')) . ']'", "[]", TestName = "The divisors of minus zero")]
  [TestCase("join(',', divisors(97))", "1,97", TestName = "The divisors of a prime")]
  [TestCase("join(',', divisors(720))", "1,2,3,4,5,6,8,9,10,12,15,16,18,20,24,30,36,40,45,48,60,72,80,90,120,144,180,240,360,720", TestName = "The divisors of 720")]
  [TestCase("join(',', factor(360))", "2,2,2,3,3,5", TestName = "The factors of 360")]
  [TestCase("'[' . join(',', factor(1)) . ']'", "[]", TestName = "The factors of 1")]
  [TestCase("join(',', factor(0))", "0", TestName = "The factors of 0")]
  [TestCase("join(',', factor(97))", "97", TestName = "The factors of a prime")]
  [TestCase("join(',', factor(1024))", "2,2,2,2,2,2,2,2,2,2", TestName = "The factors of a power of two")]
  [TestCase("join(',', factor(9223372036854775807))", "7,7,73,127,337,92737,649657", TestName = "The factors of the largest integer", Category = "Slow")]
  [TestCase("join(',', factor(9223372036854775783))", "9223372036854775783", TestName = "The factors of the largest prime", Category = "Slow")]
  [TestCase("my @d = divisors(28); return \"@d\";", "1 2 4 7 14 28", TestName = "The divisors assigned to an array")]
  [TestCase("join(',', map { divisor_sum($_) } (0, 1, 6, 12, 28))", "0,1,12,28,56", TestName = "The sums of the divisors")]
  [TestCase("divisor_sum(9223372036854775783)", "9223372036854775784", TestName = "The sum of the divisors of the largest prime", Category = "Slow")]
  public void Lists_AreNtheorys(string expression, string expected)
    => Assert.That(Run(expression.StartsWith("my", StringComparison.Ordinal) ? expression : $"return join(',', {expression});"), Is.EqualTo(expected));

  /// <summary>In scalar context <c>divisors</c> and <c>factor</c> give the number of their elements, and an array of primes its length.</summary>
  [TestCase("my $n = divisors(12); return $n;", 6, TestName = "The number of divisors")]
  [TestCase("return scalar(factor(360));", 6, TestName = "The number of factors")]
  [TestCase("return scalar(divisors(0));", 0, TestName = "No divisor of 0")]
  [TestCase("my $p = primes(20); return scalar(@$p);", 8, TestName = "The length of the array of primes")]
  [TestCase("return scalar(@{primes(1)});", 0, TestName = "The length of an empty array of primes")]
  public void TheScalarContext_IsNtheorys(string body, int expected)
    => Assert.That(Run(body, "i32"), Is.EqualTo(expected));

  /// <summary>An argument that is no integer, or a negative one where the function wants none, dies with ntheory's message.</summary>
  [TestCase("divisors(-5)", "Parameter '-5' must be a non-negative integer", TestName = "A negative integer")]
  [TestCase("factor(-5)", "Parameter '-5' must be a non-negative integer", TestName = "A negative integer of factor")]
  [TestCase("divisor_sum(-5)", "Parameter '-5' must be a non-negative integer", TestName = "A negative integer of divisor_sum")]
  [TestCase("primes(-2, 3)", "Parameter '-2' must be a non-negative integer", TestName = "A negative start")]
  [TestCase("primes(3, -2)", "Parameter '-2' must be a non-negative integer", TestName = "A negative end")]
  [TestCase("divisors(2.5)", "Parameter '2.5' must be a non-negative integer", TestName = "A fraction where an integer is not negative")]
  [TestCase("divisors('-5')", "Parameter '-5' must be a non-negative integer", TestName = "A string of a negative integer")]
  [TestCase("divisors('abc')", "Parameter 'abc' must be a non-negative integer", TestName = "A string of no number")]
  [TestCase("divisors('')", "Parameter must be a non-negative integer", TestName = "The empty string")]
  [TestCase("is_prime(2.5)", "Parameter '2.5' must be an integer", TestName = "A fraction")]
  [TestCase("is_prime('13abc')", "Parameter '13abc' must be an integer", TestName = "Digits and letters")]
  [TestCase("is_prime(' 13')", "Parameter ' 13' must be an integer", TestName = "A space in front")]
  [TestCase("is_prime('+')", "Parameter '+' must be an integer", TestName = "A sign alone")]
  [TestCase("is_prime(9.5e18)", "Parameter '9.5e+18' must be an integer", TestName = "A float written with an exponent")]
  [TestCase("is_prime('')", "Parameter must be an integer", TestName = "The empty string of is_prime")]
  [TestCase("is_prime(undef)", "Parameter must be defined", TestName = "Undef")]
  public void AWrongArgument_DiesWithNtheorysMessage(string expression, string message) {
    var module = Import($"{Use}sub f {{ my @a = ({expression}); return 'x'; }}\n1;\n", "str");
    var thrown = Assert.Catch(() => IrInterpreter.Call(module, "f", []));
    Assert.That(Inner(thrown!).Message, Is.EqualTo(message));
  }

  /// <summary>An integer beyond the 64-bit signed integers, which ntheory takes as a Math::BigInt, is refused when it runs.</summary>
  [Test]
  public void AnIntegerBeyondSixtyFourBits_IsRefusedAtRunTime() {
    var module = Import($"{Use}sub f {{ my @a = divisors('18446744073709551557'); return 'x'; }}\n1;\n", "str");
    var thrown = Assert.Catch(() => IrInterpreter.Call(module, "f", []));
    Assert.That(Inner(thrown!).Message, Is.EqualTo("Parameter '18446744073709551557' is beyond the signed 64-bit integers"));
  }

  /// <summary>A sum of divisors beyond the 64-bit signed integers overflows rather than wraps.</summary>
  [Test]
  public void ASumBeyondSixtyFourBits_Overflows() {
    var module = Import($"{Use}sub f {{ return divisor_sum(8000000000000000000); }}\n1;\n", "i64");
    Assert.That(Inner(Assert.Catch(() => IrInterpreter.Call(module, "f", []))!).Message, Is.EqualTo("integer overflow"));
  }

  private static Exception Inner(Exception thrown) => thrown is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : thrown;

  /// <summary>The module's other name, a qualified call and <c>:all</c> reach the same functions.</summary>
  [TestCase("use Math::Prime::Util qw(is_prime);\n", "return join(',', is_prime(7));", TestName = "Math::Prime::Util")]
  [TestCase("use ntheory;\n", "return join(',', ntheory::is_prime(7));", TestName = "A qualified call")]
  [TestCase("use ntheory ();\n", "return join(',', Math::Prime::Util::is_prime(7));", TestName = "A qualified call of the other name without an import")]
  [TestCase("use ntheory qw/:all/;\n", "return join(',', is_prime(7));", TestName = "Every function")]
  public void TheModule_IsReachedEveryWay(string use, string body)
    => Assert.That(Run(body, "str", use), Is.EqualTo("2"));

  /// <summary>A scalar of any kind is read by its kind: an integer as it is, a string by its text.</summary>
  [Test]
  public void AScalarOfAnyKind_IsReadByItsKind()
    => Assert.That(IrInterpreter.Call(Import($"{Use}sub g {{ my ($x) = @_; return is_prime($x); }}\nsub f {{ my $s = g(97); $s .= g(98); $s .= g('7'); return $s; }}\n1;\n", "str"), "f", []),
      Is.EqualTo("202"));

  /// <summary>A sub of the file's own takes the name over an import of <c>:all</c>.</summary>
  [Test]
  public void AnOwnSub_TakesTheName()
    => Assert.That(IrInterpreter.Call(Import("use ntheory ':all';\nsub factor { return 5; }\nsub f { return factor(7); }\n1;\n", "i32"), "f", []), Is.EqualTo(5));

  /// <summary>A function of ntheory outside this slice, or one not imported, stays refused with the name.</summary>
  [TestCase("use ntheory qw(nth_prime);\n", "return nth_prime(3);", "nth_prime", TestName = "A function of a later slice")]
  [TestCase("use ntheory qw(divisors);\n", "return is_prime(3);", "is_prime", TestName = "A function not imported")]
  [TestCase("use ntheory;\n", "return ntheory::nth_prime(3);", "ntheory::nth_prime", TestName = "A qualified function of a later slice")]
  public void OtherFunctions_AreRefused(string use, string body, string name) {
    var result = PerlFrontend.Import("nt.pl", $"{use}sub f {{ {body} }}\n1;\n");
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message.Contains($"'{name}'", StringComparison.Ordinal))),
      Is.EqualTo(new[] { ("PLY1733", true) }), string.Join("\n", result.Diagnostics));
  }

  /// <summary>A call with fewer or more arguments than the function takes is refused, as is a list of ntheory read as a reference.</summary>
  [TestCase("is_prime()", "PLY1702", TestName = "is_prime of none")]
  [TestCase("is_prime", "PLY1702", TestName = "is_prime without parentheses or arguments")]
  [TestCase("@{factor(12)}", "PLY1721", TestName = "The factors read as a reference")]
  [TestCase("is_prime(3, 5)", TestName = "is_prime of two")]
  [TestCase("primes(1, 2, 3)", TestName = "primes of three")]
  [TestCase("divisor_sum(6, 1)", TestName = "divisor_sum with a power")]
  public void WrongCalls_AreRefused(string expression, string code = "PLY1702")
    => Assert.That(PerlFrontend.Import("nt.pl", $"{Use}sub f {{ my @a = ({expression}); return 1; }}\n1;\n").Diagnostics.Select(diagnostic => diagnostic.Code),
      Is.EqualTo(new[] { code }));

  private const string Script = "use strict;\nuse warnings;\nuse ntheory qw(is_prime primes divisors factor divisor_sum);\n"
    + "print join(' ', grep { is_prime($_) } 1 .. 30), \"\\n\";\n"
    + "print join(',', @{primes(50, 80)}), \"\\n\";\n"
    + "my @numbers = (6, 28, 360);\nfor my $n (@numbers) {\n  my @d = divisors($n);\n  print \"$n: \", join(' ', @d), ' (', scalar(@d), ') sum ', divisor_sum($n), ' factors ', join('*', factor($n)), \"\\n\";\n}\n"
    + "print is_prime(1000000000039), \"\\n\";\n";

  /// <summary>What perl 5.42 with Math::Prime::Util 0.75 writes for <see cref="Script"/>.</summary>
  private const string ScriptOutput = "2 3 5 7 11 13 17 19 23 29\n53,59,61,67,71,73,79\n6: 1 2 3 6 (4) sum 12 factors 2*3\n"
    + "28: 1 2 4 7 14 28 (6) sum 56 factors 2*2*7\n360: 1 2 3 4 5 6 8 9 10 12 15 18 20 24 30 36 40 45 60 72 90 120 180 360 (24) sum 1170 factors 2*2*2*3*3*5\n2\n";

  /// <summary>The script, interpreted, writes what perl writes.</summary>
  [Test]
  public void TheScript_WritesWhatPerlWrites() {
    var result = PerlFrontend.Import("script.pl", Script);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("main");
    Assert.That(host.Output, Is.EqualTo(ScriptOutput));
  }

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
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-ntheory-").FullName;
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
