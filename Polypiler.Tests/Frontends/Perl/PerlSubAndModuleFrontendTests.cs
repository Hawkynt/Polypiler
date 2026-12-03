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

  /// <summary>An extra argument with an effect runs once, in its place, though the sub drops it.</summary>
  [Test]
  public void AnExtraArgumentWithAnEffect_IsEvaluatedAndDropped() {
    var result = ImportRaw("sub _count { my ($l) = @_; push(@$l, 1); return 1; }\nsub _h { return 2; }\nsub f { my @l = (0); my $r = _h(_count(\\@l), _count(\\@l)); return $r + scalar(@l); }", "f.return: i32\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(result.Module!.Functions.Select(function => function.Name), Has.Some.StartsWith("_h__dropping_"));
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(5));
  }

}
