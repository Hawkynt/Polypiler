using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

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

  [TestCase("sub f { my ($h) = @_; return $h->{a}; }")]
  [TestCase("sub f { my ($h) = @_; return $$h{a}; }")]
  [TestCase("sub f { my ($h) = @_; return scalar(keys(%$h)); }")]
  [TestCase("sub f { my ($h) = @_; $h->{a} = 5; return 1; }")]
  public void AParameterUsedAsAHashIsAMapFromStrings(string sub)
    => Assert.That(ParameterOf(Import(sub), "f"), Is.EqualTo(IrType.Map(IrType.String, IrType.Variant, MapOrder.Insertion)));

  [Test]
  public void AKeyTheHashOfScalarsLacksReadsAsUndef() {
    var result = Import("sub _get { my ($h, $k) = @_; return $h->{$k}; }\nsub _of { my ($v, $k) = @_; my %h = (b => $v); return _get(\\%h, $k); }\nsub g { return defined(_of(1, 'c')) ? 0 : 1; }\nsub k { return _of('x', 'b'); }", "g.return: i32\nk.return: str\n");
    Assert.That(ParameterOf(result, "_get"), Is.EqualTo(IrType.Map(IrType.String, IrType.Variant, MapOrder.Insertion)));
    Assert.That((IrInterpreter.Call(result.Module!, "g", []), IrInterpreter.Call(result.Module!, "k", [])), Is.EqualTo((1, "x")));
  }

  [Test]
  public void ARecordItsCallerPassesGivesTheCopyItsClass() {
    var result = Import("sub width { my ($r) = @_; return $r->{w} + 1; }\nsub g { return width({w => 2}); }", "g.return: i32\n");
    Assert.That(ParameterOf(result, "width"), Is.EqualTo(IrType.Map(IrType.String, IrType.Variant, MapOrder.Insertion)));
    var copy = result.Module!.Functions.Single(function => function.Name.StartsWith("width__", System.StringComparison.Ordinal));
    Assert.That(copy.Parameters[0].Type.ClassType, Is.Not.Null);
    Assert.That(IrInterpreter.Call(result.Module!, "g", []), Is.EqualTo(3));
  }

  [Test]
  public void AHashItsCallerPassesGivesTheCopyItsType() {
    var result = Import("sub width { my ($r) = @_; return $r->{w}; }\nsub g { my %h = (w => 2); return width(\\%h); }", "g.return: i32\n");
    var copy = result.Module!.Functions.Single(function => function.Name.StartsWith("width__", System.StringComparison.Ordinal));
    Assert.That(copy.Parameters[0].Type, Is.EqualTo(IrType.Map(IrType.String, IrType.I32, MapOrder.Insertion)));
    Assert.That(IrInterpreter.Call(result.Module!, "g", []), Is.EqualTo(2));
  }

  [TestCase("sub _get { my ($h) = @_; return $h->{a}; }\nsub g { my ($x) = @_; return _get($x); }")]
  [TestCase("sub _first { my ($a) = @_; return $a->[0]; }\nsub g { my ($x) = @_; return _first($x); }")]
  [TestCase("sub _get { my ($h) = @_; return $h->{a}; }\nsub g { my @l = (1); return _get(\\@l); }")]
  public void AParameterACallerPassesAnotherKindStaysAScalarAndItsUseIsRefused(string source) {
    var result = Import(source);
    Assert.That((result.Module, result.Diagnostics.Count), Is.EqualTo(((IrModule?)null, 1)));
    Assert.That(result.Diagnostics[0].Code, Is.Not.EqualTo("PLY0100"), result.Diagnostics[0].Message);
  }

  private const string Classes =
    "package Box; sub new { my ($c, $x) = @_; return bless { x => $x }, $c; } sub get { my ($s) = @_; return $s->{x}; }\n"
    + "package Sq; sub new { my ($c, $x) = @_; return bless { x => $x }, $c; } sub area { my ($s) = @_; return $s->{x} * $s->{x}; }\n"
    + "package Dbl; sub new { my ($c, $x) = @_; return bless { x => $x }, $c; } sub area { my ($s) = @_; return 2 * $s->{x}; }\n"
    + "package main;\n";

  /// <summary>#1888: a parameter a private sub calls methods on takes the one class its callers pass; perl gives 42.</summary>
  [Test]
  public void AReceiverTakesTheClassItsCallersPass() {
    var result = Import(Classes + "sub _twice { my ($b) = @_; return 2 * $b->get(); }\nsub f { return _twice(Box->new(21)); }\n", "f.return: i32\n");
    Assert.That(ParameterOf(result, "_twice").ClassType?.Name, Does.EndWith("Box"));
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(42));
  }

  /// <summary>Callers that pass two classes get a copy each, and each call goes to its class's copy; perl gives 9 + 8.</summary>
  [Test]
  public void ReceiversOfTwoClassesGetACopyEach() {
    var result = Import(Classes + "sub _area { my ($s) = @_; return $s->area(); }\nsub f { return _area(Sq->new(3)) + _area(Dbl->new(4)); }\n", "f.return: i32\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var copies = result.Module!.Functions.Where(function => function.Name.StartsWith("_area__", System.StringComparison.Ordinal)).ToArray();
    Assert.That(copies.Select(copy => copy.Parameters[0].Type.ClassType?.Name).Distinct().Count(), Is.EqualTo(2));
    Assert.That(result.Module.Functions.Any(function => function.Name == "_area"), Is.False);
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(17));
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(result.Module)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(17));
  }

  /// <summary>A Moose class passed to a private sub: the receiver reads its attribute through the class.</summary>
  [Test]
  public void AMooseReceiverTakesItsClass() {
    var result = Import("package Item; use Moose; has 'n' => (is => 'rw', isa => 'Int', default => 5); sub val { my ($s) = @_; return $s->n() * 2; }\n"
      + "package main;\nsub _v { my ($r) = @_; return $r->val(); }\nsub f { my $i = Item->new(); $i->n(5); return _v($i); }\n", "f.return: i32\n");
    Assert.That(ParameterOf(result, "_v").ClassType?.Name, Does.EndWith("Item"));
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(10));
  }

  /// <summary>A contract fixes the receiver's class: no copy is made.</summary>
  [Test]
  public void AReceiversContractWins() {
    var result = Import(Classes + "sub _twice { my ($b) = @_; return 2 * $b->get(); }\nsub f { return _twice(Box->new(21)); }\n", "f.return: i32\n_twice.b: Box\n");
    Assert.That(ParameterOf(result, "_twice").ClassType?.Name, Does.EndWith("Box"));
    Assert.That(result.Module!.Functions.Any(function => function.Name.StartsWith("_twice__", System.StringComparison.Ordinal)), Is.False);
  }

  /// <summary>
  /// A caller that passes no object leaves the receiver a scalar of any kind, and a sub others may call keeps
  /// an original whose receiver nothing types: both method calls stay refused (#1889 dispatches them).
  /// </summary>
  [TestCase("sub _twice { my ($b) = @_; return 2 * $b->get(); }\nsub f { return _twice(5); }\n")]
  [TestCase("sub twice { my ($b) = @_; return 2 * $b->get(); }\nsub f { return twice(Box->new(1)); }\n")]
  [TestCase("sub _twice { my ($b) = @_; return 2 * $b->get(); }\n")]
  public void AReceiverNoCallerTypes_StaysRefused(string source) {
    var result = Import(Classes + source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1740" }), string.Join("\n", result.Diagnostics));
  }

}
