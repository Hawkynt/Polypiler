using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Core.Recognize.Rules;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// O0627 (#4627): a remainder by a constant compared with a constant becomes a product with the inverse and one unsigned comparison,
/// with the same truth value for every operand; the oracle is the remainder itself.
/// </summary>
[TestFixture]
public sealed class DivisibilityByInverseTests {

  private static OptimizationResult Run(IrModule module, bool preferred = true) => Optimizer.Run(module, new OptimizerOptions {
    Prover = new SmtRecognitionProver(), Verify = true, Disabled = RuleTable.Default.Ids.Where(id => id != "O0627").ToHashSet(),
    Target = RuleTarget.Neutral with { DivisibilityByProduct = preferred, RangeByOneComparison = preferred }
  });

  private static IrModule Import(string source) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  private static int Remainders(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Count(node => node is IrBinary { Op: IrBinaryOp.Remainder });

  private static readonly uint[] _edges = [0, 1, 2, 0x7FFFFFFE, 0x7FFFFFFF, 0x80000000, 0x80000001, 0xFFFFFFFD, 0xFFFFFFFE, 0xFFFFFFFF];

  /// <summary>The operands a divisor is tried on: the edges of the type, those around the divisor and its largest multiples, and random ones.</summary>
  private static IEnumerable<uint> Operands(uint divisor, Random random) {
    foreach (var edge in _edges.Concat([divisor - 1, divisor, divisor + 1, 2 * divisor, uint.MaxValue / divisor * divisor, (uint)int.MaxValue / divisor * divisor, 0u - divisor, 0u - (uint)int.MaxValue / divisor * divisor]))
      foreach (var near in new[] { edge - 1, edge, edge + 1 })
        yield return near;

    for (var count = 0; count < 40; ++count) {
      var value = (uint)random.NextInt64(1L << 32);
      yield return value;
      yield return value - value % divisor;
    }
  }

  /// <summary>Every divisor from 3 to 1000 on the edges and on random operands (seed 627), equal and not equal, unsigned and signed: as the remainder says.</summary>
  [Test]
  public void EveryDivisor_GivesWhatTheRemainderGives() {
    var random = new Random(627);
    foreach (var divisor in Enumerable.Range(3, 998)) {
      var rest = random.Next(1, divisor);
      var source = Import($"bool F(uint x) => x % {divisor} == 0; public static bool G(int x) => x % {divisor} != 0; public static bool H(uint x) => x % {divisor} == {rest};");
      var after = Run(source);
      var power = int.IsPow2(divisor);
      Assert.That(Remainders(after.Module), Is.EqualTo(power ? 3 : divisor % 2 == 0 ? 1 : 0), $"divisor {divisor}");
      if (power)
        continue;

      foreach (var x in Operands((uint)divisor, random)) {
        var signed = unchecked((int)x);
        Assert.That((IrInterpreter.Call(after.Module, "F", [x]), IrInterpreter.Call(after.Module, "G", [signed]), IrInterpreter.Call(after.Module, "H", [x])),
          Is.EqualTo((x % (uint)divisor == 0, signed % divisor != 0, x % (uint)divisor == rest)), $"{x} by {divisor}, rest {rest}");
      }
    }
  }

  /// <summary>Every 32-bit operand for chosen divisors, in the arithmetic the rule writes.</summary>
  [TestCase(3u), TestCase(7u), TestCase(641u), TestCase(0x7FFFFFFFu)]
  [Category("Slow")]
  public void EveryOperand_GivesWhatTheRemainderGives(uint divisor) {
    var (inverse, bound, offset) = (O0627DivisibilityByInverse.Inverse(divisor), uint.MaxValue / divisor, (uint)int.MaxValue / divisor);
    var wrong = 0L;
    Parallel.For(0L, 1L << 16, high => {
      for (var low = 0u; low < 1u << 16; ++low) {
        var x = (uint)high << 16 | low;
        if (unchecked(x * inverse) <= bound != (x % divisor == 0) || unchecked(x * inverse + offset) <= 2 * offset != (unchecked((int)x) % (int)divisor == 0))
          System.Threading.Interlocked.Increment(ref wrong);
      }
    });
    Assert.That(wrong, Is.Zero);
  }

  [Test]
  public void Inverse_IsOneTimesTheNumber([Values(1u, 3u, 5u, 7u, 641u, 0x7FFFFFFFu, 0xFFFFFFFFu)] uint odd)
    => Assert.That(unchecked(odd * O0627DivisibilityByInverse.Inverse(odd)), Is.EqualTo(1u));

  /// <summary>What stays: a power of two, a divisor of 1 or below 0, another width, a computed divisor, a remainder used otherwise; none is reported.</summary>
  [TestCase("bool F(uint x) => x % 8 == 0;")]
  [TestCase("bool F(uint x) => x % 1 == 0;")]
  [TestCase("bool F(int x) => x % -3 == 0;")]
  [TestCase("bool F(ulong x) => x % 3 == 0;")]
  [TestCase("bool F(uint x, uint d) => x % d == 0;")]
  [TestCase("bool F(uint x) => x % 3 < 1;")]
  [TestCase("bool F(uint x, uint y) => x % 3 == y;")]
  [TestCase("uint F(uint x) { var r = x % 3; return r == 0 ? 9 : r; }")]
  public void AnotherShape_StaysSilently(string source) {
    var after = Run(Import(source));
    Assert.That((after.Applications.Count, after.Notes.Count), Is.EqualTo((0, 0)));
  }

  /// <summary>What is refused with its reason: a signed remainder compared with another value, one no remainder has, an even divisor of a computed value.</summary>
  [TestCase("bool F(int x) => x % 3 == 1;", "compared with a value other than a remainder of the divisor")]
  [TestCase("bool F(uint x) => x % 3 == 5;", "compared with a value other than a remainder of the divisor")]
  [TestCase("bool F(uint x) => x % 6 == 1;", "even divisor of a computed value")]
  [TestCase("bool F(uint x) => (x ^ 5) % 6 == 0;", "even divisor of a computed value")]
  public void AMeantShape_IsRefusedByName(string source, string reason) {
    var after = Run(Import(source));
    Assert.That(after.Applications, Is.Empty);
    Assert.That(after.Notes, Has.Some.Contains(reason));
  }

  /// <summary>A computed value under an odd divisor is read once, an effect in it stays one.</summary>
  [Test]
  public void AComputedValue_IsReadOnce() {
    var after = Run(Import("bool F(uint[] a, uint i) => a[i] % 5 == 0;"));
    Assert.That((after.Applications.Count, IrTree.Nodes(after.Module.Functions[0].Body).Count(node => node is IrArrayLoad)), Is.EqualTo((1, 1)));
  }

  [Test]
  public void ATargetThatDoesNotPreferIt_KeepsTheRemainder() => Assert.That(Run(Import("bool F(uint x) => x % 3 == 0;"), false).Applications, Is.Empty);

}
