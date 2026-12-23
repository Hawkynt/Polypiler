using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// A list literal assigned to an array holds values of different kinds as perl does: its elements are of
/// the type every item shares, the wider of numbers of one kind, and a scalar of any kind where no single
/// type holds them all. Every expected value is what perl 5 gives.
/// </summary>
[TestFixture]
public sealed class PerlMixedListTests {

  private static IrModule Import(string source, string contracts) {
    var result = PerlFrontend.Import("mixed.pl", source, new PerlImportOptions { Contracts = contracts });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static object? Run(string body, string returned)
    => IrInterpreter.Call(Import($"sub f {{ {body} }}\n1;\n", $"f.return: {returned}"), "f", []);

  /// <summary>An array of values of different kinds gives what perl gives.</summary>
  [TestCase("my @p = ('a', 1, 'b', 2); return join(',', @p);", "str", "a,1,b,2", TestName = "Strings and integers joined")]
  [TestCase("my @r = (1, 'x'); return $r[1];", "str", "x", TestName = "An integer first, a string read")]
  [TestCase("my @r = (1, 'x'); return $r[0] + 1;", "f64", 2.0, TestName = "An integer first, arithmetic on it")]
  [TestCase("my @p = ('a', 1, 'b', 2); return $p[1] + 1;", "f64", 2.0, TestName = "Arithmetic on an element after a string")]
  [TestCase("my @p = ('a', 1, 'b', 2); return scalar(@p);", "i32", 4, TestName = "The count of a mixed array")]
  [TestCase("my @p = ('a', 1, 2.5); my $s = ''; foreach my $v (@p) { $s .= \"<$v>\"; } return $s;", "str", "<a><1><2.5>", TestName = "A foreach over a mixed array")]
  [TestCase("my @q = ('a', 1); @q = ('y', 'z'); return join('', @q);", "str", "yz", TestName = "Strings assigned to a mixed array declared before")]
  [TestCase("my @q = ('a', 1); @q = (2, 'z'); return join('', @q);", "str", "2z", TestName = "A mixed list assigned to a mixed array declared before")]
  [TestCase("my @q = ('a', 'b'); @q = ('y', 'z'); return join('', @q);", "str", "yz", TestName = "Strings assigned to an array of strings declared before")]
  public void AMixedArray_IsPerlsValue(string body, string returned, object expected)
    => Assert.That(Run(body, returned), Is.EqualTo(expected));

  /// <summary>An integer and a number with a fraction keep both values; strings alone stay strings.</summary>
  [TestCase("my @n = (1, 2.5); return $n[0] + $n[1];", "f64", 3.5, TestName = "An integer and a float add up")]
  [TestCase("my @s = ('a', 'b'); return $s[0] . $s[1];", "str", "ab", TestName = "Strings only")]
  public void ASingleKindList_KeepsItsType(string body, string returned, object expected)
    => Assert.That(Run(body, returned), Is.EqualTo(expected));

  /// <summary>The element type is the one the items share, the variant where they share none.</summary>
  [TestCase("my @s = ('a', 'b'); return 1;", "str", TestName = "Strings only are a list of strings")]
  [TestCase("my @n = (1, 2); return 1;", "i32", TestName = "Integers only are a list of integers")]
  [TestCase("my @n = (1, 3000000000); return 1;", "i64", TestName = "Integers of different widths share the wider")]
  [TestCase("my @n = (1, 2.5); return 1;", "variant", TestName = "An integer and a float are a list of variants")]
  [TestCase("my @p = ('a', 1); return 1;", "variant", TestName = "A string and an integer are a list of variants")]
  public void TheElementType_IsTheSharedOne(string body, string element) {
    var module = Import($"sub f {{ {body} }}\n1;\n", "f.return: i32");
    var list = IrTree.Nodes(module.Functions.Single(function => function.Name == "f").Body).OfType<IrCollection>().First(node => node.Op == IrCollectionOp.ListOf);
    Assert.That(list.Type.Element!.ToString(), Is.EqualTo(element));
  }

  /// <summary>A value of another kind assigned to an array of one kind declared before is refused, not built as ill-typed IR.</summary>
  [Test]
  public void AMixedListIntoAnArrayOfStrings_IsRefused()
    => Assert.That(PerlFrontend.Import("mixed.pl", "sub f { my @q = ('a', 'b'); @q = ('y', 2); return 1; }\n1;\n").Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1702" }));

  /// <summary>The C# of a mixed array compiles and gives what perl gives.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfAMixedArray_GivesPerlsText() {
    var module = Import("sub f { my @p = ('a', 1, 'b', 2.5); return join(',', @p) . '|' . ($p[1] + 1); }\n1;\n", "f.return: str");
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo("a,1,b,2.5|2"));
  }

}
