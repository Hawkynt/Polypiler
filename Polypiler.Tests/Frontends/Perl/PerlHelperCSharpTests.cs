using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.Frontends.Perl.Semantics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// The helpers of Perl's semantics table compile in C# without complaint (#1781): a helper that refuses
/// a value of no element of the table ends in its throw, with no unreachable <c>return</c> after it.
/// </summary>
[TestFixture]
public sealed class PerlHelperCSharpTests {

  private static IrModule Import(string source) {
    var result = PerlFrontend.Import("t.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  /// <summary>The texts a scalar of any kind holds: a number, a number with leading space and trailing text, and the empty text.</summary>
  private static readonly string[] _texts = ["12", " 7x", ""];

  /// <summary>Arithmetic and text on a scalar of any kind compile with warnings as errors and compute what perl computes.</summary>
  [TestCase(0, 13L, "<12>")]
  [TestCase(1, 8L, "< 7x>")]
  [TestCase(2, 1L, "<>")]
  public void HelpersCompileWithWarningsAsErrors(int index, long sum, string joined) {
    var module = Import("sub f { my ($x) = @_; return $x + 1; }\nsub g { my ($x) = @_; return \"<\" . $x . \">\"; }\n1;\n");
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    var text = _texts[index];
    Assert.That((compiled.Method("f").Invoke(null, [text]), compiled.Method("g").Invoke(null, [text])), Is.EqualTo(((object)sum, (object)joined)));
  }

  /// <summary>A reference converted to a number is still refused, by the throw that now ends the helper.</summary>
  [Test]
  public void AReferenceConvertedStillThrows() {
    var module = Import("sub f { my ($x) = @_; return $x + 1; }\n1;\n");
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    var thrown = Assert.Throws<System.Reflection.TargetInvocationException>(() => compiled.Method("f").Invoke(null, [new object()]));
    Assert.That(thrown!.InnerException, Is.InstanceOf<InvalidCastException>().With.Message.EqualTo(PerlHelpers.RefusedMessage));
  }

  /// <summary>
  /// <c>++</c> on a scalar of any kind, perl's magic increment through <c>looks_like_number</c>, compiles with
  /// warnings as errors (#1921) and gives what perl gives.
  /// </summary>
  [TestCase("12", 13L)]
  [TestCase("a9", "b0")]
  [TestCase("Az", "Ba")]
  [TestCase("zz", "aaa")]
  public void TheIncrementCompilesWithWarningsAsErrors(string text, object expected) {
    var module = Import("sub f { my ($x) = @_; $x++; return $x; }\n1;\n");
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, [text]), Is.EqualTo(expected));
  }

  /// <summary>Every helper that refuses ends in its throw: no statement follows it in the IR.</summary>
  [Test]
  public void ARefusalEndsItsHelper() {
    var helpers = PerlHelpers.All.Values.Where(function => function.Body.Statements.OfType<IrThrow>().Any()).ToList();
    Assert.That(helpers, Is.Not.Empty);
    foreach (var helper in helpers)
      Assert.That(helper.Body.Statements[^1], Is.InstanceOf<IrThrow>(), helper.Name);
  }

}
