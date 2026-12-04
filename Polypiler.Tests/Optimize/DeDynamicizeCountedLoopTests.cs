using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Tests.Frontends.Perl;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The counted loops of the de-dynamicization: a counter that the loop's test bounds and one statement
/// of each pass steps up, and the sums that add a term per pass, bounded by counting the passes, so
/// that perl's integer arithmetic on them is proven to stay in the IVs. Every typed module computes
/// what the module of variants computes.
/// </summary>
[TestFixture]
public sealed class DeDynamicizeCountedLoopTests {

  private static IrModule Import(string body, string contract) {
    var result = PerlFrontend.Import("loop.pl", $"use strict;\nuse warnings;\n{body}\n1;\n", new PerlImportOptions { Contracts = contract });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static IrModule Typed(IrModule module) {
    var typed = DeDynamicize.Run(module, PerlFrontend.Semantics, DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    return typed;
  }

  private static IrType TypeOf(IrModule module, string function, string local)
    => module.Functions.Single(candidate => candidate.Name == function).Locals.Single(candidate => candidate.Name == local).Type;

  /// <summary>The typed module returns what the module of variants returns, for each argument.</summary>
  private static void SameResults(IrModule module, IrModule typed, params object[] arguments) {
    foreach (var argument in arguments)
      Assert.That(PerlScalars.Call(typed, "f", argument), Is.EqualTo(PerlScalars.Call(module, "f", argument)), $"f({argument})");
  }

  private const string Sum = """
    sub f {
      my ($n) = @_;
      my $acc = 0;
      my $i = 1;
      while ($i <= $n) {
        $acc = $acc + $i;
        $i = $i + 1;
      }
      return $acc;
    }
    """;

  [Test]
  public void ASumOfACountedLoop_IsAnIv() {
    var module = Import(Sum, "f.n: i32\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.EqualTo(IrType.I64));
    Assert.That(TypeOf(typed, "f", "i"), Is.EqualTo(IrType.I64));
    Assert.That(IrTree.Nodes(typed.Functions.Single(function => function.Name == "f").Body).OfType<IrCall>(), Is.Empty, "no helper is left");
    SameResults(module, typed, 0, 1, 10, 65535, -5);
  }

  [TestCase("$n >= $i", Description = "the limit on the left")]
  [TestCase("$i < $n + 1", Description = "below the limit")]
  [TestCase("$n + 1 > $i", Description = "below the limit, on the left")]
  public void EveryOrderOfTheTest_Counts(string test) {
    var module = Import(Sum.Replace("$i <= $n", test, System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.EqualTo(IrType.I64));
    SameResults(module, typed, 0, 3, 100);
  }

  [Test]
  public void TermsBelowZero_BoundTheSumFromBelow() {
    var module = Import(Sum.Replace("$acc + $i", "$acc + (0 - $i)", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.EqualTo(IrType.I64));
    SameResults(module, typed, 0, 7, 1000);
  }

  [Test]
  public void ALimitOfTheWholeIvs_ProvesNoBound() {
    var module = Import(Sum, "f.n: i64\nf.return: i64\n");
    Assert.That(TypeOf(Typed(module), "f", "acc"), Is.Not.EqualTo(IrType.I64), "2^63 passes may sum past the IVs");
  }

  [Test]
  public void ALimitOfTheU32_SumsPastTheIvs() {
    var module = Import(Sum, "f.n: u32\nf.return: i64\n");
    Assert.That(TypeOf(Typed(module), "f", "acc"), Is.Not.EqualTo(IrType.I64), "2^32 terms of up to 2^32 each");
  }

  [Test]
  public void ACounterThatNextSkips_CountsNoPasses() {
    var module = Import(Sum.Replace("$acc = $acc + $i;", "$acc = $acc + $i;\n    next if $acc > 100;", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    Assert.That(TypeOf(Typed(module), "f", "acc"), Is.Not.EqualTo(IrType.I64), "a pass that skips the step does not count");
  }

  [Test]
  public void ACounterSteppedTwice_IsNoCounter() {
    var module = Import(Sum.Replace("$i = $i + 1;", "$i = $i + 1;\n    $i = $i + 1;", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.Not.EqualTo(IrType.I64));
    SameResults(module, typed, 0, 9);
  }

  [Test]
  public void ACounterSteppedConditionally_IsNoCounter() {
    var module = Import(Sum.Replace("$i = $i + 1;", "if ($acc > 0) { $i = $i + 1; } else { $i = $i + 2; }", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    Assert.That(TypeOf(Typed(module), "f", "acc"), Is.Not.EqualTo(IrType.I64));
  }

  [Test]
  public void ACounterSteppedDown_IsNoCounter() {
    var module = Import(Sum.Replace("$i = $i + 1;", "$i = $i + -1;", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    Assert.That(TypeOf(Typed(module), "f", "acc"), Is.Not.EqualTo(IrType.I64));
  }

  [Test]
  public void ASumInANestedLoop_IsNoSum() {
    var module = Import(Sum.Replace("$acc = $acc + $i;", "my $j = 0;\n    while ($j < 3) { $acc = $acc + $i; $j = $j + 1; }", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.Not.EqualTo(IrType.I64), "the inner loop adds many terms per pass");
    SameResults(module, typed, 0, 4);
  }

  [Test]
  public void ASumThatAddsItself_IsNoSum() {
    var module = Import(Sum.Replace("$acc = $acc + $i;", "$acc = $acc + $acc + $i;", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.Not.EqualTo(IrType.I64), "it doubles each pass");
    SameResults(module, typed, 0, 5, 70);
  }

  [Test]
  public void ASumOfTwoAssignments_CountsBoth() {
    var module = Import(Sum.Replace("$acc = $acc + $i;", "$acc = $acc + $i;\n    if ($i > 2) { $acc = $acc + 1; }", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.EqualTo(IrType.I64));
    SameResults(module, typed, 0, 2, 3, 50);
  }

  [Test]
  public void ASumOfTermsOfTwoKinds_IsNoSum() {
    var module = Import(Sum.Replace("$acc = $acc + $i;", "$acc = $acc + $i;\n    $acc = $acc + 0.5;", System.StringComparison.Ordinal), "f.n: i32\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.Not.EqualTo(IrType.I64));
    SameResults(module, typed, 0, 3);
  }

  [Test]
  public void ALoopThatNeverPasses_KeepsItsStart() {
    var module = Import(Sum.Replace("my $i = 1;", "my $i = 200;", System.StringComparison.Ordinal), "f.n: i8\nf.return: i64\n");
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "f", "acc"), Is.EqualTo(IrType.I64));
    SameResults(module, typed, (sbyte)0, (sbyte)-128, (sbyte)127);
  }

}
