using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// A number used as a key of a hash literal is stored as its text, as perl stores every key (#1961).
/// Every expected value is what perl 5 gives.
/// </summary>
[TestFixture]
public sealed class PerlNumberKeyTests {

  private static IrModule Import(string source) {
    var result = PerlFrontend.Import("keys.pl", source, new PerlImportOptions { Contracts = "f.return: i32" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>An element of a hash keyed by numbers is perl's.</summary>
  [TestCase("my %h = (10 => 1); return $h{'10'};", 1, TestName = "An integer key read by its text")]
  [TestCase("my %h = (2.5 => 2); return $h{'2.5'};", 2, TestName = "A float key read by its text")]
  [TestCase("my %h = (10 => 1); return $h{10};", 1, TestName = "An integer key read by the number")]
  [TestCase("my %h = (-3 => 5, 0 => 6); return $h{'-3'} * 10 + $h{'0'};", 56, TestName = "A negative and a zero key")]
  [TestCase("my %h = (a => 1); return $h{a};", 1, TestName = "A word key")]
  [TestCase("my %h = (1 => 2); %h = (3 => 4); return $h{3};", 4, TestName = "A hash declared before")]
  [TestCase("my $k = 7; my %h = ($k => 8); return $h{'7'};", 8, TestName = "A key in a variable")]
  public void AHashKeyedByNumbers_IsPerls(string body, int expected)
    => Assert.That(IrInterpreter.Call(Import($"sub f {{ {body} }}\n1;\n"), "f", []), Is.EqualTo(expected));

  /// <summary>The C# of a hash keyed by numbers compiles and gives perl's values.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfAHashKeyedByNumbers_GivesPerlsValues() {
    var module = Import("sub f { my %h = (10 => 1, 2.5 => 2); return $h{'10'} * 10 + $h{'2.5'}; }\n1;\n");
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(12));
  }

}
