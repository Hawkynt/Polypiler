using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// perl's <c>foreach</c> aliasing (#1997 step 3, ADR 0013): the loop variable is the element itself, so a
/// write of it is a write of the element, also before a <c>next</c> or <c>last</c>. The frontend binds a
/// reference local to each element. Every expected value is what perl 5 gives.
/// </summary>
[TestFixture]
public sealed class PerlForeachAliasTests {

  private static IrModule Import(string body) {
    var result = PerlFrontend.Import("alias.pl", $"sub f {{ {body} }}\n1;\n", new PerlImportOptions { Contracts = "f.return: str" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static IrFunction F(IrModule module) => module.Functions.Single(function => function.Name == "f");

  /// <summary>Every statement of a block, those of the blocks in it included.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock block)
    => block.Statements.SelectMany(statement => new[] { statement }.Concat(IrTree.Blocks(statement).SelectMany(Statements)));

  /// <summary>A loop that writes its variable writes the elements of the array, as perl does.</summary>
  [TestCase("my @a = (1, 2, 3, 4); $_ *= 2 for @a; return \"@a\";", "2 4 6 8", TestName = "A statement modifier doubles every element")]
  [TestCase("my @b = (5, 6, 7); for my $x (@b) { $x += 1; next if $x == 7; $x *= 10; } return \"@b\";", "60 7 80", TestName = "A write before next is kept")]
  [TestCase("my @a = (3, 4); for my $x (@a) { last if $x == 4; $x = 0; } return \"@a\";", "0 4", TestName = "A write before last is kept")]
  [TestCase("my @a = (1, 2, 3); foreach my $x (@a) { $x++; } return \"@a\";", "2 3 4", TestName = "A step as a statement")]
  [TestCase("my @a = (1.5, 2.5); $_ -= 1 for @a; return \"@a\";", "0.5 1.5", TestName = "Floats")]
  public void AWriteOfTheLoopVariable_IsAWriteOfTheElement(string body, string expected)
    => Assert.That(IrInterpreter.Call(Import(body), "f", []), Is.EqualTo(expected));

  /// <summary>The loop variable is a reference local bound to the element at the start of each pass.</summary>
  [Test]
  public void TheLoopVariable_IsAReferenceToTheElement() {
    var function = F(Import("my @a = (1, 2, 3, 4); $_ *= 2 for @a; return \"@a\";"));
    var binding = Statements(function.Body).OfType<IrDeclare>().Single(declare => declare.Local.IsReference);
    Assert.That(binding.Initializer, Is.TypeOf<IrRef>());
    Assert.That(Statements(function.Body).OfType<IrRefStore>(), Is.Not.Empty);
  }

  /// <summary>Test design, error path of the rewrite: a step whose value is used keeps the copy written back at the end of the pass, with perl's result.</summary>
  [Test]
  public void AStepWhoseValueIsUsed_KeepsTheCopy() {
    var module = Import("my @a = (1, 2, 3); my $s = 0; for my $x (@a) { $s += $x++; } return \"@a $s\";");
    Assert.That(Statements(F(module).Body).OfType<IrDeclare>().Any(declare => declare.Local.IsReference), Is.False);
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo("2 3 4 6"));
  }

  /// <summary>A loop that only reads its variable keeps the plain copy.</summary>
  [Test]
  public void ALoopThatOnlyReads_TakesNoReference() {
    var module = Import("my @a = (1, 2); my $s = 0; for my $x (@a) { $s += $x; } return \"$s\";");
    Assert.That(IrReferences.Uses(F(module)), Is.False);
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo("3"));
  }

}
