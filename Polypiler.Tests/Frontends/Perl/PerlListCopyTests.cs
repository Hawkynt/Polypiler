using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1915: a list assigned to a single array or hash copies the arrays and hashes on its right side, as
/// perl interpolates them into the list (perlop, "List value constructors"), and replaces what the
/// target held. Every expected value is what perl 5 gives for the same sub.
/// </summary>
[TestFixture]
public sealed class PerlListCopyTests {

  private static string Returned(string body) {
    var result = PerlFrontend.Import("copy.pl", $"sub f {{ {body} }}\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    // The interpreter writes a scalar of any kind as its tag and its value: "I64 2", "Str 0,1".
    var returned = System.Convert.ToString(IrInterpreter.Call(result.Module!, "f", []), System.Globalization.CultureInfo.InvariantCulture)!;
    return returned[(returned.IndexOf(' ', System.StringComparison.Ordinal) + 1)..];
  }

  /// <summary>The arrays and hashes of the right side are copied, element by element and pair by pair.</summary>
  [TestCase("my @l = (1, 2); my @m = @l; return scalar(@m);", "2", TestName = "An array copied")]
  [TestCase("my @l = (1, 2); my @m = @l; push @m, 3; return scalar(@l) * 10 + scalar(@m);", "23", TestName = "The copy is an array of its own")]
  [TestCase("my @l = (1, 2); my @m = (0, @l, 3); return join(',', @m);", "0,1,2,3", TestName = "An array among scalars")]
  [TestCase("my @l = (1, 2); my @m = (@l, @l); return scalar(@m);", "4", TestName = "Two arrays")]
  [TestCase("my @l = (1); my @s = ('x'); my @m = (@l, @s, 2); return join(',', @m);", "1,x,2", TestName = "Arrays of different element types are scalars of any kind (#1953)")]
  [TestCase("my @e; my @m = @e; return scalar(@m);", "0", TestName = "An empty array")]
  [TestCase("my @m = (1, 2); @m = (@m, 4); return join(',', @m);", "1,2,4", TestName = "The array itself on the right side")]
  [TestCase("my $r = [1, 2]; my @m = @$r; return scalar(@m);", "2", TestName = "A dereferenced array")]
  [TestCase("my %h = (a => 1); my %k = %h; return $k{a};", "1", TestName = "A hash copied")]
  [TestCase("my %h = (a => 1); my %k = %h; $k{a} = 5; return $h{a};", "1", TestName = "The copy is a hash of its own")]
  [TestCase("my %h = (a => 1); my %k = (%h, b => 2); return $k{a} + $k{b};", "3", TestName = "A hash before pairs")]
  [TestCase("my %h = (a => 1); my %k = (b => 2, %h); return $k{a} + $k{b};", "3", TestName = "A hash after pairs")]
  [TestCase("my %k = (x => 1); %k = (y => 2); return scalar(keys %k);", "1", TestName = "A list assigned to a hash replaces it")]
  public void AListAssignment_CopiesAsPerlDoes(string body, string expected)
    => Assert.That(Returned(body), Is.EqualTo(expected));

  /// <summary>
  /// #1977: an array declared with elements of one kind that is later given elements of another holds
  /// scalars of any kind from its declaration on, as the fixpoint of ADR 0300 widens a place; nothing is refused.
  /// </summary>
  [TestCase("my @m = (1); my @s = ('x', 'y'); @m = (@s, 2); return join(',', @m);", "x,y,2", TestName = "An array of strings into an array of integers declared before")]
  [TestCase("my @m = (1, 2); my @s = ('x'); @m = (@s); return scalar(@m) . $m[0];", "1x", TestName = "The widened array holds what it is given")]
  [TestCase("my @m = (1); my @s = ('x'); @m = (@s); my @t = (2.5); @m = (@t); return $m[0] + 1;", "3.5", TestName = "An array widened once takes every kind after")]
  [TestCase("my @m; my @s = ('x'); @m = (@s); return $m[0];", "x", TestName = "An array declared without elements, widened")]
  public void AnArrayGivenElementsOfAnotherKind_HoldsScalarsOfAnyKind(string body, string expected) {
    Assert.That(Returned(body), Is.EqualTo(expected));
    var f = PerlFrontend.Import("copy.pl", $"sub f {{ {body} }}\n").Module!.Functions.Single(function => function.Name == "f");
    Assert.That(f.Locals.First(local => local.Name == "m").Type, Is.EqualTo(IrType.List(IrType.Variant)));
  }

  /// <summary>The C# of the copies compiles without complaint and, run, gives what perl gives.</summary>
  [Test]
  public void TheCSharpOfTheCopies_GivesWhatPerlGives() {
    var result = PerlFrontend.Import("copy.pl", "sub f { my @l = (1, 2); my @m = (0, @l); my %h = (a => 1); my %k = (x => 9); %k = (%h, b => 2); return scalar(@m) * 10 + scalar(keys %k); }\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(result.Module!)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(32L));
  }

  /// <summary>What the copy cannot hold, or a list that does not pair up, is refused rather than translated.</summary>
  [TestCase("my %h = (a => 1); my %k = ('b', %h); return 1;", "PLY1741", TestName = "A hash where a value stands")]
  [TestCase("my @l = ('a', 'b'); my %k = (@l, 'c', 'd'); return 1;", "PLY1741", TestName = "An array among other items assigned to a hash")]
  [TestCase("my %k = (a => 1, 'b'); return 1;", "PLY1741", TestName = "An odd number of elements for a hash")]
  public void AListThatDoesNotFit_IsRefused(string body, string code)
    => Assert.That(PerlFrontend.Import("copy.pl", $"sub f {{ {body} }}\n").Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

}
