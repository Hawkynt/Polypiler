using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #2000: an array or a hash declared without a value holds scalars of any kind, as perl's do, rather
/// than integers a guessed default made of every value stored in it. Every expected value is what perl
/// 5.42 gives.
/// </summary>
[TestFixture]
public sealed class PerlDeclaredContainerTests {

  private static IrModule Import(string body) {
    var result = PerlFrontend.Import("declared.pl", $"sub f {{ {body} }}\n1;\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>The sub returns what perl's returns, as lowered and as typed by the framework.</summary>
  [TestCase("my @a; push @a, 2.5; return $a[0];", 2.5, TestName = "A fraction pushed onto an empty array")]
  [TestCase("my %h; $h{k} = \"x\"; return $h{k};", "x", TestName = "A string stored in an empty hash")]
  [TestCase("my @a; push @a, 1; push @a, 2; return $a[0] + $a[1];", 3L, TestName = "Integers pushed onto an empty array")]
  [TestCase("my @a; push @a, 1, \"b\"; return join(\",\", @a);", "1,b", TestName = "Values of two kinds")]
  [TestCase("my @a; return scalar(@a);", 0L, TestName = "An array never stored in")]
  [TestCase("my %h; $h{a} = 1.5; $h{b} = 2; return $h{a} + $h{b};", 3.5, TestName = "A hash of a fraction and an integer")]
  public void TheSub_ReturnsWhatPerlReturns(string body, object expected) {
    var module = Import(body);
    Assert.That(PerlScalars.Call(module, "f"), Is.EqualTo(expected));
    var typed = DeDynamicize.Run(module, PerlFrontend.Semantics, DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    Assert.That(PerlScalars.Call(typed, "f"), Is.EqualTo(expected));
  }

  /// <summary>The C# of a fraction pushed onto an empty array gives the fraction.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfAFractionPushed_GivesTheFraction() {
    var module = DeDynamicize.Run(Import("my @a; push @a, 2.5; return $a[0];"), PerlFrontend.Semantics, DeDynamicizeOptions.Default);
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(2.5));
  }

}
