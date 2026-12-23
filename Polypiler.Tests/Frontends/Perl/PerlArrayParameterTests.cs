using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #2001: a sub that unpacks its arguments into an array takes perl's flattened argument list in a new
/// array of scalars of any kind, whatever its callers pass. Every expected value is what perl 5.42 gives.
/// </summary>
[TestFixture]
public sealed class PerlArrayParameterTests {

  private static IrModule Import(string source, string contracts = "") {
    var result = PerlFrontend.Import("slurp.pl", source + "\n1;\n", new PerlImportOptions { Contracts = contracts });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary><c>f</c> returns what perl's returns, as lowered and as typed by the framework.</summary>
  [TestCase("sub g { my (@l) = @_; return $l[0]; } sub f { my @m = (2, 3); return g(@m); }", 2L, TestName = "An array of integers")]
  [TestCase("sub g { my (@l) = @_; return $l[0]; } sub f { my @m = (2.5); return g(@m); }", 2.5, TestName = "An array of fractions")]
  [TestCase("sub g { my (@l) = @_; return join(\"\", @l); } sub f { my @m = (\"a\", \"b\"); return g(@m); }", "ab", TestName = "An array of strings")]
  [TestCase("sub g { my ($x, @rest) = @_; return $x . \":\" . join(\" \", @rest); } sub f { my @m = (2, 3); return g(1, @m); }", "1:2 3", TestName = "A scalar, then an array")]
  [TestCase("sub g { my (@l) = @_; return scalar(@l); } sub f { my @e; return g(@e); }", 0L, TestName = "An empty array")]
  [TestCase("sub g { my (@l) = @_; return join(\",\", @l); } sub f { my %h = (a => 1); return g(%h); }", "a,1", TestName = "A hash, by its key and value")]
  [TestCase("sub g { my (@l) = @_; $l[0] = 9; return 0; } sub f { my @m = (2, 3); g(@m); return $m[0]; }", 2L, TestName = "The sub's array is a copy")]
  [TestCase("sub g { my (@l, $y) = @_; return defined($y) ? 1 : scalar(@l); } sub f { return g(4, 5); }", 2L, TestName = "A scalar after the array is left undef")]
  [TestCase("sub g { my (@l) = @_; return $l[0] + $l[1]; } sub f { return g(1.5, 2); }", 3.5, TestName = "Scalars alone")]
  [TestCase("sub g { my (@l) = @_; return scalar(@l); } sub f { return g(); }", 0L, TestName = "No arguments")]
  public void F_ReturnsWhatPerlReturns(string source, object expected) {
    var module = Import(source);
    Assert.That(PerlScalars.Call(module, "f"), Is.EqualTo(expected));
    var typed = DeDynamicize.Run(module, PerlFrontend.Semantics, DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    Assert.That(PerlScalars.Call(typed, "f"), Is.EqualTo(expected));
  }

  [Test]
  public void AContract_KeepsTheArraysType() {
    var module = Import("sub g { my (@l) = @_; return $l[0] + $l[1]; } sub f { my @m = (2, 3); return g(@m); }", "g.l: list<i64>");
    Assert.That(module.Functions.Single(function => function.Name == "g").Parameters.Single().Type, Is.EqualTo(IrType.List(IrType.I64)));
    Assert.That(PerlScalars.Call(module, "f"), Is.EqualTo(5L));
  }

  [Test]
  public void ASequence_PassesItsElements() {
    var module = Import("sub g { my (@l) = @_; return $l[0] + $l[1]; } sub f { my ($b) = @_; return g(@$b); }", "f.b: seq<i64>");
    Assert.That(PerlScalars.Call(module, "f", new long[] { 2, 3 }), Is.EqualTo(5L));
  }

  /// <summary>The C# of an array of fractions passed on gives the fraction.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfAnArrayPassedOn_GivesItsElement() {
    var module = DeDynamicize.Run(Import("sub g { my (@l) = @_; return $l[0]; } sub f { my @m = (2.5); return g(@m); }"), PerlFrontend.Semantics, DeDynamicizeOptions.Default);
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(2.5));
  }

}
