using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>Tests for Perl subs, signatures, closures, packages, Exporter, core modules and Test::More (#436).</summary>
[TestFixture]
public sealed class PerlSubAndModuleFrontendTests {

  private static PerlImportResult ImportRaw(string source, string contracts = "")
    => PerlFrontend.Import("mod.pm", source, new PerlImportOptions { Contracts = contracts });

  [Test]
  public void ParameterForms_Exporter_CoreCallMap_AndSignatures_Work() {
    const string src = """
      package Sample::Math;
      use strict;
      use warnings;
      use Exporter qw(import);
      use feature qw(signatures);
      no warnings qw(experimental::signatures);
      use List::Util qw(min max);
      use POSIX qw(floor ceil);
      our @EXPORT_OK = qw(via_list via_shift via_elem via_sig use_core);

      sub via_list {
        my ($a, $b) = @_;
        return $a + $b;
      }
      sub via_shift {
        my $a = shift;
        my $b = shift;
        return $a - $b;
      }
      sub via_elem {
        return $_[0] * $_[1];
      }
      sub via_sig ($a, $b) {
        return $a + $b * 2;
      }
      sub use_core {
        my ($x, $y) = @_;
        return min($x, $y) + max($x, $y);
      }
      sub _private_helper {
        my ($x) = @_;
        return $x + 1;
      }
      1;
      """;
    const string contracts = """
      Sample::Math::via_list.a: i32
      Sample::Math::via_list.b: i32
      Sample::Math::via_list.return: i32
      Sample::Math::via_shift.a: i32
      Sample::Math::via_shift.b: i32
      Sample::Math::via_shift.return: i32
      Sample::Math::via_elem.arg0: i32
      Sample::Math::via_elem.arg1: i32
      Sample::Math::via_elem.return: i32
      Sample::Math::via_sig.a: i32
      Sample::Math::via_sig.b: i32
      Sample::Math::via_sig.return: i32
      Sample::Math::use_core.x: i32
      Sample::Math::use_core.y: i32
      Sample::Math::use_core.return: i32
      Sample::Math::_private_helper.x: i32
      Sample::Math::_private_helper.return: i32
      """;
    var res = ImportRaw(src, contracts);
    Assert.That(res.Diagnostics, Is.Empty, string.Join("\n", res.Diagnostics));
    var mod = res.Module!;
    Assert.That(IrVerifier.Verify(mod), Is.Empty);
    Assert.That(res.Exports, Does.Contain("Sample::Math::via_list"));
    Assert.That(res.Exports, Does.Not.Contain("Sample::Math::_private_helper"));

    Assert.That(IrInterpreter.Call(mod, "via_list", [3, 4]), Is.EqualTo(7));
    Assert.That(IrInterpreter.Call(mod, "via_shift", [10, 3]), Is.EqualTo(7));
    Assert.That(IrInterpreter.Call(mod, "via_elem", [6, 7]), Is.EqualTo(42));
    Assert.That(IrInterpreter.Call(mod, "via_sig", [3, 4]), Is.EqualTo(11));
    Assert.That(IrInterpreter.Call(mod, "use_core", [3, 9]), Is.EqualTo(12));
  }

  [TestCase("package Sub::Pkg;\nsub f { return 1; }\nsub _g { return 2; }\n1;")]
  [TestCase("package Sub::Pkg;\nour @EXPORT_OK = qw(f);\nsub f { return 1; }\nsub h { return 3; }\n1;")]
  public void AnExportListOrElseEverySubButThePrivateOnesIsAPackagesInterface(string source) {
    var result = ImportRaw(source, "Sub::Pkg::f.return: i32\nSub::Pkg::_g.return: i32\nSub::Pkg::h.return: i32\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(result.Exports, Is.EqualTo(new[] { "Sub::Pkg::f" }));
  }

  [Test]
  public void UnknownModule_AndEscapingClosure_AreRefused() {
    var unknown = ImportRaw("use Data::Dumper;\nsub f { return 1; }");
    Assert.That(unknown.Diagnostics.Select(d => d.Code), Has.Some.EqualTo("PLY1733"));

    var escaping = ImportRaw("sub make_adder { use integer; my ($k) = @_; my $f = sub { my ($x) = @_; use integer; return $x + $k; }; return $f; }");
    Assert.That(escaping.Diagnostics.Select(d => d.Code), Has.Some.EqualTo("PLY1732"));
  }

  /// <summary>
  /// #1765: a call with more arguments than the sub unpacks passes them in @_, which the sub reads no
  /// further - they are evaluated after the others and dropped; one with fewer gives undef in the rest.
  /// </summary>
  [TestCase("sub _h { return 2; }\nsub f { my ($x) = @_; return _h($x) + 1; }", 3)]
  [TestCase("sub _n { return $_[1]; }\nsub f { return _n(1, 2, 3); }", 2)]
  [TestCase("sub _h { my ($a) = @_; return $a; }\nsub f { my ($x) = @_; return _h($x, _h(5)) + 0; }", 4)]
  [TestCase("sub _v { my ($a) = @_; $a = 1; return; }\nsub _h { return 9; }\nsub f { my ($x) = @_; _v($x, _h()); return $x; }", 4)]
  [TestCase("sub _d { my ($a, $b) = @_; return defined($b) ? 1 : 0; }\nsub f { my ($x) = @_; return _d($x); }", 0)]
  [TestCase("sub _d { my ($a, $b) = @_; return defined($b) ? 1 : 0; }\nsub f { my ($x) = @_; return _d($x, 2); }", 1)]
  public void ACallWithMoreOrFewerArgumentsThanTheSubUnpacks_RunsAsPerlDoes(string source, int expected) {
    var result = ImportRaw(source, "f.x: i32\nf.return: i32\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var arguments = result.Module!.Functions.Single(function => function.Name == "f").Parameters.Count == 0 ? new object[0] : [4];
    Assert.That(IrInterpreter.Call(result.Module!, "f", arguments), Is.EqualTo(expected));
  }

  /// <summary>
  /// #1765: a sub that reads <c>@_</c> beyond its unpacking takes every argument in its <c>@_</c> list,
  /// as perl passes them; its unpacked scalars and leading <c>shift</c>s read the list. The list holds the
  /// one type every caller passes, scalars of any kind where the callers' arguments are mixed or no caller
  /// passes any. The expected values are perl 5's.
  /// </summary>
  [TestCase("sub _n { my ($a) = @_; return scalar(@_); }\nsub f { return _n(1, 2, 3); }", 3, "list<i32>")]
  [TestCase("sub _l { my ($a) = @_; return $_[1]; }\nsub f { return _l(1, 2); }", 2, "list<i32>")]
  [TestCase("sub _s { my $t = 0; foreach my $v (@_) { $t += $v; } return $t; }\nsub f { return _s(1, 2, 3); }", 6, "list<i32>")]
  [TestCase("sub _s { my $a = shift; return scalar(@_) + $a; }\nsub f { return _s(10, 1, 2); }", 12, "list<i32>")]
  [TestCase("sub _s { my $a = shift; return scalar(@_); }\nsub f { return _s(); }", 0, "list<variant>")]
  [TestCase("sub _d { my ($a, $b) = @_; return defined($b) ? scalar(@_) : -scalar(@_); }\nsub f { return _d(1); }", -1, "list<i32>")]
  [TestCase("sub _z { return $_[-1]; }\nsub f { return _z(4, 5, 6); }", 6, "list<i32>")]
  [TestCase("sub _p { my ($a) = @_; my $i = 2; return $_[$i] + $_[5]; }\nsub f { return _p(1, 2, 3); }", 3, "list<i32>")]
  [TestCase("sub _e { my ($a) = @_; return $_[$a - 4] + $_[$_[0] - 7]; }\nsub f { return _e(5, 6); }", 11, "list<i32>")]
  [TestCase("sub _c { my $a = shift; return scalar(@_); }\nsub f { return _c('a', 'b') + _c('c'); }", 1, "list<str>")]
  [TestCase("sub _m { return scalar(@_); }\nsub f { return _m(1, 'a') + _m(2); }", 3, "list<variant>")]
  [TestCase("sub _m { return scalar(@_); }\nsub f { return _m(1, 2) + _m(); }", 2, "list<i32>")]
  public void ASubThatReadsItsArgumentList_TakesEveryArgument(string source, int expected, string list) {
    var result = ImportRaw(source, "f.return: i32\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(result.Module!.Functions.Single(function => function.Name.StartsWith('_')).Parameters.Select(parameter => parameter.Type.ToString()), Is.EqualTo(new[] { list }));
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(expected));
  }

  /// <summary>
  /// Callers that pass the @_ list of a sub different types get a copy each, as array parameters do; a sub
  /// others may call keeps its list of scalars of any kind and gets a copy for its callers' type.
  /// </summary>
  [TestCase("sub _m { return scalar(@_); }\nsub f { return _m(1, 2) + _m('a'); }", "_m__", 3, new[] { "list<i32>", "list<str>" })]
  [TestCase("sub cnt { return scalar(@_); }\nsub f { return cnt(1, 2); }", "cnt__", 2, new[] { "list<i32>" })]
  public void CallersThatPassTheArgumentListDifferentTypes_GetACopyEach(string source, string prefix, int expected, string[] lists) {
    var result = ImportRaw(source, "f.return: i32\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var copies = result.Module!.Functions.Where(function => function.Name.StartsWith(prefix, System.StringComparison.Ordinal));
    Assert.That(copies.Select(copy => copy.Parameters.Single().Type.ToString()), Is.EquivalentTo(lists));
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(expected));
  }

  /// <summary>What a sub that reads its @_ as a list cannot take is refused by the frontend, never left as ill-typed IR.</summary>
  [TestCase("sub _n { return scalar(@_); }\nsub f { my @x = (1, 2); return _n(@x); }", "a list flattened into the @_")]
  [TestCase("sub _n { my ($a, @r) = @_; return scalar(@_); }\nsub f { return _n(1, 2); }", "the array @r unpacked from an @_")]
  public void WhatTheArgumentListCannotTake_IsRefused(string source, string refusal) {
    var result = ImportRaw(source, "f.return: i32\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Some.EqualTo("PLY1730"));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(refusal));
  }

  /// <summary>An anonymous sub inside one that reads its @_ as a list has an @_ of its own.</summary>
  [Test]
  public void TheArgumentListOfTheSubAround_IsNotAnAnonymousSubs() {
    var result = ImportRaw("sub _n { my $g = sub { return scalar(@_); }; return scalar(@_); }\nsub f { return _n(1, 2); }", "f.return: i32\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("@_ outside parameter unpacking"));
  }

  /// <summary>An extra argument with an effect runs once, in its place, though the sub drops it.</summary>
  [Test]
  public void AnExtraArgumentWithAnEffect_IsEvaluatedAndDropped() {
    var result = ImportRaw("sub _count { my ($l) = @_; push(@$l, 1); return 1; }\nsub _h { return 2; }\nsub f { my @l = (0); my $r = _h(_count(\\@l), _count(\\@l)); return $r + scalar(@l); }", "f.return: i32\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(result.Module!.Functions.Select(function => function.Name), Has.Some.StartsWith("_h__dropping_"));
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(5));
  }

}
