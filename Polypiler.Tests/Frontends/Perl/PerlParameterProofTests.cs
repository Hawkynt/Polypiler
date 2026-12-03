using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>A scalar parameter without a contract that its sub dereferences as an array is an array reference (#1595).</summary>
[TestFixture]
public sealed class PerlParameterProofTests {

  private static PerlImportResult Import(string source, string contracts = "")
    => PerlFrontend.Import("params.pl", source, new PerlImportOptions { Contracts = contracts });

  private static IrType ParameterOf(PerlImportResult result, string function) {
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type;
  }

  [TestCase("sub f { my ($a) = @_; return $a->[0]; }", 1)]
  [TestCase("sub f { my ($a) = @_; return scalar(@$a); }", 1)]
  [TestCase("sub f { my ($a) = @_; return $#$a; }", 1)]
  [TestCase("sub f { my ($a) = @_; return $$a[1]; }", 1)]
  [TestCase("sub f { my $a = shift; $a->[0] = 5; return 1; }", 1)]
  [TestCase("sub f { my ($a) = @_; my $t = 0; for my $x (@$a) { $t += $x; } return $t; }", 1)]
  [TestCase("sub f { my ($m) = @_; return $m->[0]->[1]; }", 2)]
  [TestCase("sub f { my ($m) = @_; return $m->[0][1]; }", 2)]
  [TestCase("sub f { my ($c) = @_; return $c->[0][1][2]; }", 3)]
  public void AParameterIndexedAsAnArrayIsAListAsDeepAsItIsIndexed(string sub, int depth) {
    var expected = IrType.Variant;
    for (var level = 0; level < depth; ++level)
      expected = IrType.List(expected);
    Assert.That(ParameterOf(Import(sub), "f"), Is.EqualTo(expected));
  }

  [TestCase("sub f { my ($a) = @_; return $a + 1; }")]
  [TestCase("sub f { my ($s) = @_; return length($s); }")]
  [TestCase("sub f { my ($a, $b) = @_; return $b->[0]; }")]
  public void AParameterNotIndexedAsAnArrayStaysAScalarOfAnyKind(string sub)
    => Assert.That(ParameterOf(Import(sub), "f").IsVariant, Is.True);

  [Test]
  public void TheProvenListIsIndexedAndCountedLikeAnyOther() {
    var result = Import("sub sum { my ($a) = @_; my $t = 0; for my $i (0 .. $#$a) { $t += $a->[$i]; } return $t; }");
    var list = IrType.List(IrType.Variant);
    Assert.That(ParameterOf(result, "sum"), Is.EqualTo(list));
  }

  [Test]
  public void AContractIsKeptOverTheProof()
    => Assert.That(ParameterOf(Import("sub f { my ($a) = @_; return $a->[0]; }", "f.a: list<i32>\nf.return: i32\n"), "f"), Is.EqualTo(IrType.List(IrType.I32)));

  [Test]
  public void AnInnerSubTakesTheListTypeItsCallersPass() {
    var result = Import("sub _first { my ($a) = @_; return $a->[0]; }\nsub g { my @l = (5, 6); return _first(\\@l); }", "g.return: i32\n");
    var list = result.Module!.Functions.Single(function => function.Name == "g").Locals.Single(local => local.Name == "l").Type;
    Assert.That(ParameterOf(result, "_first"), Is.EqualTo(list));
    Assert.That(list.Element!.IsVariant, Is.False);
    Assert.That(IrInterpreter.Call(result.Module!, "g", []), Is.EqualTo(5));
  }

  [Test]
  public void ASubOthersMayCallKeepsItsListOfScalarsAndGetsACopyForItsCallersType() {
    var result = Import("sub first { my ($a) = @_; return $a->[0]; }\nsub g { my @l = (5, 6); return first(\\@l); }", "g.return: i32\n");
    Assert.That(ParameterOf(result, "first"), Is.EqualTo(IrType.List(IrType.Variant)));
    var copy = result.Module!.Functions.Single(function => function.Name.StartsWith("first__", System.StringComparison.Ordinal));
    Assert.That((copy.IsPublic, copy.Parameters[0].Type.Element!.IsVariant), Is.EqualTo((false, false)));
    Assert.That(IrInterpreter.Call(result.Module!, "g", []), Is.EqualTo(5));
  }

  [Test]
  public void CallersThatPassDifferentListsGetACopyEach() {
    var result = Import("sub _first { my ($a) = @_; return $a->[0]; }\nsub g { my @l = (5, 6); return _first(\\@l); }\nsub h { my @s = ('x', 'y'); return _first(\\@s); }", "g.return: i32\nh.return: str\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var copies = result.Module!.Functions.Where(function => function.Name.StartsWith("_first__", System.StringComparison.Ordinal)).ToArray();
    Assert.That(copies.Select(copy => copy.Parameters[0].Type).Distinct().Count(), Is.EqualTo(2));
    Assert.That((IrInterpreter.Call(result.Module!, "g", []), IrInterpreter.Call(result.Module!, "h", [])), Is.EqualTo((5, "x")));
  }

  [Test]
  public void TwoParametersWhoseCallersDisagreeAreNotCopiedAndTheSubIsRefused() {
    var result = Import("sub _pair { my ($a, $b) = @_; return $a->[0]; }\nsub g { my @l = (5); my @s = ('x'); return _pair(\\@l, \\@s); }\nsub h { my @l = (5); my @s = ('x'); return _pair(\\@s, \\@l); }");
    Assert.That((result.Module, result.Diagnostics.Count > 0), Is.EqualTo(((IrModule?)null, true)));
  }

}
