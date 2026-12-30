using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1952: <c>push</c> and <c>unshift</c> as statements add every value of their list, an array among
/// them as its elements; several values used as a value are refused rather than translated wrongly.
/// Every expected value is what perl 5 gives.
/// </summary>
[TestFixture]
public sealed class PerlPushAllTests {

  private static IrModule Import(string body) {
    var result = PerlFrontend.Import("push.pl", $"sub f {{ {body} return join(' ', @l); }}\n1;\n", new PerlImportOptions { Contracts = "f.return: str" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>The array holds what perl's holds.</summary>
  [TestCase("my @l = (1); push @l, 2, 3;", "1 2 3", TestName = "A push of several values")]
  [TestCase("my @l = (1); unshift @l, 8, 9;", "8 9 1", TestName = "An unshift of several values")]
  [TestCase("my @l = (5); my @m = (6, 7); push @l, @m;", "5 6 7", TestName = "An array pushed")]
  [TestCase("my @l = (5); my @m = (6, 7); unshift @l, @m, 4;", "6 7 4 5", TestName = "An array and a value unshifted")]
  [TestCase("my @l = (1, 2); push @l, @l;", "1 2 1 2", TestName = "The array pushed onto itself")]
  [TestCase("my @l = (1); my @e = (); push @l, @e;", "1", TestName = "An empty array pushed")]
  [TestCase("my @l = (1); push @l, 4;", "1 4", TestName = "One value")]
  [TestCase("my @l = (1); unshift @l, 0;", "0 1", TestName = "One value in front")]
  [TestCase("my @l = (1); my $r = [2, 3]; push @l, @$r;", "1 2 3", TestName = "The array a reference holds")]
  public void PushAndUnshift_AddEveryValue(string body, string expected)
    => Assert.That(IrInterpreter.Call(Import(body), "f", []), Is.EqualTo(expected));

  /// <summary>The C# of a push of several values gives what perl gives.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfAPushOfSeveralValues_GivesPerlsArray() {
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(Import("my @l = (1); my @m = (6, 7); push @l, 2, @m; unshift @l, 0, 9;"))[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo("0 9 1 2 6 7"));
  }

  /// <summary>Several values, or an array, as a value give the new length, as perl's do (#1907).</summary>
  [TestCase("my @l = (1); my $n = push @l, 2, 3;", 3, TestName = "Several values as a value")]
  [TestCase("my @l = (1); my @m = (2); my $n = unshift @l, @m;", 2, TestName = "An array as a value")]
  public void SeveralValuesAsAValue_GiveTheNewLength(string body, int expected) {
    var result = PerlFrontend.Import("push.pl", $"sub f {{ {body} return $n; }}\n1;\n", new PerlImportOptions { Contracts = "f.return: i64" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(System.Convert.ToInt32(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(expected));
  }

  /// <summary>A push onto no array is refused.</summary>
  [TestCase("sub f { my %h = (a => 1); push %h, 2, 3; return 1; }\n1;\n", TestName = "A push onto a hash")]
  public void WhatPushDoesNotTake_IsRefused(string source)
    => Assert.That(PerlFrontend.Import("push.pl", source).Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1720" }));

}
