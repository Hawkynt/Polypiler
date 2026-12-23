using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// An element of a hash of strings, which has no optional form to hold a missing value, reads as a
/// scalar of any kind - the string, or <c>undef</c> where the key is missing; and a value with a fraction
/// stored where only integers are held is refused rather than built as ill-typed IR.
/// Every expected value is what perl 5 gives.
/// </summary>
[TestFixture]
public sealed class PerlStringHashTests {

  private static IrModule Import(string source, string contracts) {
    var result = PerlFrontend.Import("hash.pl", source, new PerlImportOptions { Contracts = contracts });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>An element of a hash of strings gives what perl gives.</summary>
  [TestCase("sub f { my ($k) = @_; my %h = (z => 'q'); return $h{z}; }\n1;\n", "f.k: str\nf.return: str", "q", TestName = "A key that is there")]
  [TestCase("sub f { my ($k) = @_; my %h = (z => 'q'); return $h{y}; }\n1;\n", "f.k: str\nf.return: str", "", TestName = "A missing key is undef, the empty text")]
  [TestCase("sub f { my ($k) = @_; my %h = (z => 'q'); return $h{z} . '!'; }\n1;\n", "f.k: str\nf.return: str", "q!", TestName = "An element in a concatenation")]
  [TestCase("sub f { my ($k) = @_; my %h = (z => 'q', y => 'r'); return $h{$k}; }\n1;\n", "f.k: str\nf.return: str", "r", TestName = "A key in a variable")]
  public void AnElementOfAHashOfStrings_IsPerlsValue(string source, string contracts, string expected)
    => Assert.That(IrInterpreter.Call(Import(source, contracts), "f", ["y"]), Is.EqualTo(expected));

  /// <summary><c>defined</c> tells a missing key from one that is there.</summary>
  [TestCase("z", 1, TestName = "Defined where the key is there")]
  [TestCase("w", 0, TestName = "Not defined where the key is missing")]
  public void DefinedOfAnElement_TellsAMissingKey(string key, int expected) {
    var module = Import("sub f { my ($k) = @_; my %h = (z => 'q'); return defined($h{$k}) ? 1 : 0; }\n1;\n", "f.k: str\nf.return: i32");
    Assert.That(IrInterpreter.Call(module, "f", [key]), Is.EqualTo(expected));
  }

  /// <summary>The C# of a read of a hash of strings compiles and gives the element and the empty text.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfTheRead_GivesTheElement() {
    var module = Import("sub f { my ($k) = @_; my %h = (z => 'q'); return $h{$k} . '|'; }\n1;\n", "f.k: str\nf.return: str");
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That((compiled.Method("f").Invoke(null, ["z"]), compiled.Method("f").Invoke(null, ["w"])), Is.EqualTo(("q|", "|")));
  }

  /// <summary>A value with a fraction stored in an element of an array of integers is refused; a scalar takes it.</summary>
  [TestCase("sub f { my @a = (2, 4); for (@a) { $_ /= 2; } return $a[0]; }\n1;\n", TestName = "Into the element a foreach aliases")]
  [TestCase("sub f { my @a = (2, 5); $a[1] /= 2; return $a[1]; }\n1;\n", TestName = "Into an element")]
  public void AFractionIntoAnArrayOfIntegers_IsRefused(string source)
    => Assert.That(PerlFrontend.Import("div.pl", source).Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1702" }));

  /// <summary>A scalar divided keeps its fraction, as perl's does.</summary>
  [Test]
  public void AScalarDivided_KeepsItsFraction()
    => Assert.That(IrInterpreter.Call(Import("sub f { my $x = 5; $x /= 2; return $x; }\n1;\n", "f.return: f64"), "f", []), Is.EqualTo(2.5));

}
