using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// O0633 (#4632): two comparisons of a value with constant bounds become one unsigned comparison with the same truth value for
/// every operand; the oracle is the pair itself.
/// </summary>
[TestFixture]
public sealed class RangeTestTests {

  private static OptimizationResult Run(IrModule module, bool preferred = true) => Optimizer.Run(module, new OptimizerOptions {
    Prover = new SmtRecognitionProver(), Verify = true, Disabled = RuleTable.Default.Ids.Where(id => id != "O0633").ToHashSet(),
    Target = RuleTarget.Neutral with { DivisibilityByProduct = preferred, RangeByOneComparison = preferred }
  });

  private static IrModule Import(string source) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  private static int Comparisons(IrModule module) => IrTree.Nodes(module.Functions[0].Body)
    .Count(node => node is IrBinary { Op: IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual });

  /// <summary>The operands of a type: every one of up to 16 bits, else the edges and those around the bounds of the cases.</summary>
  private static IEnumerable<object> Operands(IrType type) => type.Kind switch {
    IrTypeKind.I8 => Enumerable.Range(sbyte.MinValue, 256).Select(value => (object)(sbyte)value),
    IrTypeKind.U8 => Enumerable.Range(0, 256).Select(value => (object)(byte)value),
    IrTypeKind.I16 => Enumerable.Range(short.MinValue, 65536).Select(value => (object)(short)value),
    IrTypeKind.U16 => Enumerable.Range(0, 65536).Select(value => (object)(ushort)value),
    IrTypeKind.I32 => new[] { int.MinValue, int.MinValue + 1, -1001, -1000, -999, -4, -3, -2, -1, 0, 1, 4, 5, 6, 8, 9, 10, 46, 47, 48, 49, 56, 57, 58, 59, int.MaxValue - 1, int.MaxValue }.Cast<object>(),
    _ => new[] { 0u, 1u, 9u, 10u, 11u, 47u, 48u, 57u, 58u, 0x7FFFFFFFu, 0x80000000u, 0x80000001u, 0xEFFFFFFFu, 0xF0000000u, 0xF0000001u, uint.MaxValue }.Cast<object>()
  };

  /// <summary>Each type, the inside and the outside, strict comparisons, the value on the right, bounds on both sides of zero, one value alone.</summary>
  [TestCase("bool F(int x) => x >= 48 && x <= 57;")]
  [TestCase("bool F(int x) => x < 48 || x > 57;")]
  [TestCase("bool F(int x) => 5 < x && x < 9;")]
  [TestCase("bool F(int x) => 5 >= x || 9 <= x;")]
  [TestCase("bool F(int x) => x <= 4 && x >= -1000;")]
  [TestCase("bool F(int x) => x >= 0 && x < 10;")]
  [TestCase("bool F(int x) => x > 47 && x < 49;")]
  [TestCase("bool F(uint x) => x >= 10 && x <= 0xF0000000;")]
  [TestCase("bool F(uint x) => x < 0x80000000 || x > 0xF0000000;")]
  [TestCase("bool F(sbyte x) => x >= -3 && x <= 4;")]
  [TestCase("bool F(byte x) => x >= 100 && x < 200;")]
  [TestCase("bool F(short x) => x < -300 || x > 300;")]
  [TestCase("bool F(char x) => x >= 'a' && x <= 'z';")]
  [TestCase("bool F(ushort x) => x > 1 && x < 65000;")]
  public void ARangeTest_IsOneComparison(string source) {
    var before = Import(source);
    var after = Run(before);
    Assert.That((after.Applications.Count, Comparisons(after.Module)), Is.EqualTo((1, 1)), string.Join("; ", after.Notes));
    Assert.That(after.Notes, Has.Some.Contains("smt-bitvector"));
    foreach (var operand in Operands(before.Functions[0].Parameters[0].Type))
      if (!Equals(IrInterpreter.Call(after.Module, "F", [operand]), IrInterpreter.Call(before, "F", [operand])))
        Assert.Fail($"{source} differs for {operand}");
  }

  /// <summary>What stays without a word: different values, two lower bounds, another width, a bound at an end of the type, another operator.</summary>
  [TestCase("bool F(int x, int y) => x >= 48 && y <= 57;")]
  [TestCase("bool F(int x) => x >= 48 && x >= 57;")]
  [TestCase("bool F(long x) => x >= 48 && x <= 57;")]
  [TestCase("bool F(int x) => x >= int.MinValue && x <= 57;")]
  [TestCase("bool F(uint x) => x >= 0 && x <= 57;")]
  [TestCase("bool F(int x) => x == 48 && x <= 57;")]
  [TestCase("bool F(double x) => x >= 48 && x <= 57;")]
  [TestCase("bool F(int x) => x < 48 && x > 57;", "the bounds are in the wrong order")]
  [TestCase("bool F(int x) => x >= 5 && x <= 3;", "the bounds are in the wrong order")]
  [TestCase("bool F(int x, int lo, int hi) => x >= lo && x <= hi;", "a bound is no constant")]
  [TestCase("bool F(int x, int hi) => x >= 5 && x <= hi;", "a bound is no constant")]
  [TestCase("bool F(int[] a, int i) => a[i] >= 48 && a[i] <= 57;", "operand may trap or have effects")]
  public void AnotherShape_Stays(string source, string? reason = null) {
    var after = Run(Import(source));
    Assert.That(after.Applications, Is.Empty);
    Assert.That(after.Notes, reason is null ? Is.Empty : Has.Some.Contains(reason));
  }

  [Test]
  public void ATargetThatDoesNotPreferIt_KeepsThePair() => Assert.That(Run(Import("bool F(int x) => x >= 48 && x <= 57;"), false).Applications, Is.Empty);

  /// <summary>Without a prover nothing is accepted.</summary>
  [Test]
  public void WithoutAProof_ThePairStays() {
    var after = Optimizer.Run(Import("bool F(int x) => x >= 48 && x <= 57;"), new OptimizerOptions {
      Disabled = RuleTable.Default.Ids.Where(id => id != "O0633").ToHashSet(), Target = RuleTarget.Neutral with { RangeByOneComparison = true }
    });
    Assert.That(after.Applications, Is.Empty);
  }

}
