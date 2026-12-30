using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Tests.Frontends.Perl;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The functions the host can call (#1978, ADR 0300 decision 3), for a frontend that leaves its
/// scalars to the pipeline as variants: Perl's. A public sub keeps the signature of variants any
/// caller can use and gets a typed clone for each signature the module's own calls pass, up to the
/// budget; a private sub whose calls agree is that clone under its own name. Every typed module
/// computes what the module of variants computes.
/// </summary>
[TestFixture]
public sealed class DeDynamicizeEntryPointTests {

  private static IrModule Import(string source) {
    var result = PerlFrontend.Import("entry.pl", $"use strict;\nuse warnings;\n{source}\n1;\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(result.Module!.DynamicSemantics, Is.Not.Null);
    return result.Module!;
  }

  private static IrModule Typed(IrModule module, DeDynamicizeOptions? options = null) {
    var typed = DeDynamicize.Run(module, PerlFrontend.Semantics, options ?? DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    Assert.That(PerlScalars.Call(typed, "run"), Is.EqualTo(PerlScalars.Call(module, "run")), "run()");
    return typed;
  }

  private static IrFunction Function(IrModule module, string name) => module.Functions.Single(function => function.Name == name);

  private static string[] Parameters(IrFunction function) => [.. function.Parameters.Select(parameter => parameter.Type.ToString())];

  /// <summary>The functions of the module a function calls, the helpers of the language aside.</summary>
  private static string[] Calls(IrModule module, string caller)
    => [.. IrTree.Nodes(Function(module, caller).Body).OfType<IrCall>().Select(call => call.Function).Where(name => !PerlFrontend.Semantics.IsHelper(name) && module.Functions.Any(function => function.Name == name)).Distinct().Order()];

  private const string Public = """
    sub scale { my ($x, $y) = @_; return $x * $y; }
    sub run { my $n = 21; return scale($n, 2); }
    """;

  [Test]
  public void APublicSubCalledWithIntegers_KeepsItsVariants_AndTheCallGoesToAnIntegerClone() {
    var typed = Typed(Import(Public));
    Assert.That(Parameters(Function(typed, "scale")), Is.EqualTo(new[] { "variant", "variant" }), "the host may call it with anything");
    var clone = typed.Functions.Single(function => function.SpecialisedFrom == "scale");
    Assert.That(Parameters(clone), Is.EqualTo(new[] { "i64", "i64" }));
    Assert.That(Calls(typed, "run"), Is.EqualTo(new[] { clone.Name }));
    Assert.That(PerlScalars.Call(typed, "scale", "3", 1.5), Is.EqualTo(4.5), "the kept sub takes what the host passes");
  }

  [Test]
  public void APrivateSubWhoseCallsAgree_IsTypedUnderItsOwnName() {
    var typed = Typed(Import("""
      sub _scale { my ($x, $y) = @_; return $x * $y; }
      sub run { my $n = 21; my $m = 3; return _scale($n, 2) + _scale($m, 4); }
      """));
    Assert.That(typed.Functions.Where(function => function.Name.StartsWith("_scale")).Select(function => function.Name), Is.EqualTo(new[] { "_scale" }));
    Assert.That(Parameters(Function(typed, "_scale")), Is.EqualTo(new[] { "i64", "i64" }));
  }

  [Test]
  public void ASignatureBeyondTheBudget_CallsTheDynamicSub() {
    var typed = Typed(Import("""
      sub scale { my ($x, $y) = @_; return $x * $y; }
      sub run { my $n = 21; my $r = 1.5; return scale($n, 2) + scale($r, 2); }
      """), new DeDynamicizeOptions { MostClones = 1 });
    var clone = typed.Functions.Single(function => function.SpecialisedFrom == "scale");
    Assert.That(Calls(typed, "run"), Is.EqualTo(new[] { "scale", clone.Name }.Order().ToArray()), "the second signature calls the sub itself");
  }

  [Test]
  public void APublicSubNoCallReaches_StaysAsItIs() {
    var module = Import("""
      sub scale { my ($x, $y) = @_; return $x * $y; }
      sub run { return 42; }
      """);
    var typed = Typed(module);
    Assert.That(typed.Functions.Where(function => function.SpecialisedFrom is not null), Is.Empty);
    Assert.That(Parameters(Function(typed, "scale")), Is.EqualTo(new[] { "variant", "variant" }));
    Assert.That(Function(typed, "scale").ReturnType, Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void AnOperandTheRewriteTriedToExpand_LeavesNoTemporaryBehind() {
    var typed = DeDynamicize.Run(Import("""
      sub scale { my ($x, $y) = @_; return $x * $y; }
      sub twice { my ($v) = @_; return scale($v, 2); }
      sub run { return twice(21) + scale(1.5, 2); }
      """), PerlFrontend.Semantics, new DeDynamicizeOptions { Unions = true });
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    Assert.That(typed.Functions.Where(function => function.Locals.Any(local => local.Name.StartsWith("union"))), Is.Not.Empty);
    foreach (var function in typed.Functions) {
      var bound = IrTree.Nodes(function.Body).OfType<IrBind>().Select(bind => bind.Local.Name).ToHashSet();
      Assert.That(function.Locals.Where(local => local.Name.StartsWith("union")).Select(local => local.Name), Is.SubsetOf(bound), function.Name);
    }
  }

}
