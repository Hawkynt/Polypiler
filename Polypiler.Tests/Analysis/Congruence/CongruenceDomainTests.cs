using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis.Congruence;
using Polypiler.Core.IR;
using Fact = Polypiler.Core.Analysis.Congruence.Congruence;

namespace Polypiler.Tests.Analysis;

/// <summary>The congruence lattice (#84): normalization, join, meet by the Chinese remainder theorem, the lattice laws and the transfer functions at width 6.</summary>
[TestFixture]
public sealed class CongruenceDomainTests {

  private static readonly CongruenceDomain _domain = CongruenceDomain.Instance;

  /// <summary>Every fact with a modulus of at most 12: the residues of each modulus 1 … 12, the constants 0 … 12, and Unreachable.</summary>
  private static IReadOnlyList<Fact> SmallFacts { get; } = [
    .. Enumerable.Range(1, 12).SelectMany(m => Enumerable.Range(0, m).Select(r => Fact.Of(m, r))),
    .. Enumerable.Range(0, 13).Select(c => Fact.Constant(c)),
    Fact.Unreachable
  ];

  /// <summary>The values of width 6 a fact allows.</summary>
  private static IEnumerable<long> Members(Fact fact, int width = 6) => Enumerable.Range(0, 1 << width).Where(value => fact.Allows(value)).Select(value => (long)value);

  [Test]
  public void Of_NormalizesTheResidue() {
    Assert.That(Fact.Of(8, 10), Is.EqualTo(new Fact(8, 2)));
    Assert.That(Fact.Of(8, -3), Is.EqualTo(new Fact(8, 5)));
    Assert.That(Fact.Of(1, 7), Is.EqualTo(Fact.Unknown));
    Assert.That(Fact.Of(0, -3), Is.EqualTo(Fact.Constant(-3)));
    Assert.That(() => Fact.Of(-2, 0), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void TheSpecialFacts_SayWhatTheyAre() {
    Assert.That((Fact.Unknown.IsUnknown, Fact.Unknown.IsConstant, Fact.Unknown.IsUnreachable), Is.EqualTo((true, false, false)));
    Assert.That((Fact.Unreachable.IsUnknown, Fact.Unreachable.IsConstant, Fact.Unreachable.IsUnreachable), Is.EqualTo((false, false, true)));
    Assert.That((Fact.Constant(5).IsConstant, Fact.Constant(5).Residue), Is.EqualTo((true, (BigInteger)5)));
    Assert.That(Fact.Domain, Is.SameAs(_domain));
    Assert.That((_domain.Name, _domain.Unknown, _domain.Unreachable), Is.EqualTo(("congruence", Fact.Unknown, Fact.Unreachable)));
  }

  [TestCase(8, 0, 4, true)]
  [TestCase(8, 4, 8, false)]
  [TestCase(8, 4, 4, true)]
  [TestCase(1, 0, 1, true)]
  [TestCase(1, 0, 2, false)]
  [TestCase(0, 12, 6, true)]
  [TestCase(0, 13, 6, false)]
  public void IsMultipleOf_AsksModulusAndResidue(int modulus, int residue, int k, bool expected)
    => Assert.That(Fact.Of(modulus, residue).IsMultipleOf(k), Is.EqualTo(expected));

  [Test]
  public void IsMultipleOf_HoldsForUnreachable_AndRefusesANonPositiveNumber() {
    Assert.That(Fact.Unreachable.IsMultipleOf(7), Is.True);
    Assert.That(() => Fact.Unknown.IsMultipleOf(0), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void Allows_ReadsTheResidue() {
    Assert.That((Fact.Of(8, 2).Allows(10), Fact.Of(8, 2).Allows(11), Fact.Constant(5).Allows(5), Fact.Constant(5).Allows(13)), Is.EqualTo((true, false, true, false)));
    Assert.That((Fact.Unknown.Allows(99), Fact.Unreachable.Allows(0)), Is.EqualTo((true, false)));
  }

  // 4 - joins of constants, 2 - the loop's phi

  [Test]
  public void Join_IsTheSmallestCosetHoldingBoth() {
    Assert.That(_domain.Join(Fact.Constant(5), Fact.Constant(5)), Is.EqualTo(Fact.Constant(5)));
    Assert.That(_domain.Join(Fact.Constant(5), Fact.Constant(6)), Is.EqualTo(Fact.Unknown));
    Assert.That(_domain.Join(Fact.Constant(3), Fact.Constant(7)), Is.EqualTo(Fact.Of(4, 3)));
    Assert.That(_domain.Join(Fact.Constant(0), Fact.Of(4, 0)), Is.EqualTo(Fact.Of(4, 0)));
    Assert.That(_domain.Join(Fact.Of(12, 2), Fact.Of(8, 6)), Is.EqualTo(Fact.Of(4, 2)));
    Assert.That((_domain.Join(Fact.Unreachable, Fact.Of(3, 1)), _domain.Join(Fact.Of(3, 1), Fact.Unreachable)), Is.EqualTo((Fact.Of(3, 1), Fact.Of(3, 1))));
    Assert.That(_domain.Widen(Fact.Constant(0), Fact.Constant(4)), Is.EqualTo(Fact.Of(4, 0)));
  }

  // 8 - meet by the Chinese remainder theorem

  [Test]
  public void Meet_SolvesTheChineseRemainderTheorem() {
    Assert.That(_domain.Meet(Fact.Of(4, 1), Fact.Of(6, 3)), Is.EqualTo(Fact.Of(12, 9)));
    Assert.That(_domain.Meet(Fact.Of(4, 1), Fact.Of(6, 2)), Is.EqualTo(Fact.Unreachable));
    Assert.That(_domain.Meet(Fact.Of(3, 2), Fact.Of(5, 4)), Is.EqualTo(Fact.Of(15, 14)));
    Assert.That(_domain.Meet(Fact.Of(8, 3), Fact.Of(4, 3)), Is.EqualTo(Fact.Of(8, 3)));
    Assert.That(_domain.Meet(Fact.Constant(9), Fact.Of(4, 1)), Is.EqualTo(Fact.Constant(9)));
    Assert.That(_domain.Meet(Fact.Of(4, 1), Fact.Constant(10)), Is.EqualTo(Fact.Unreachable));
    Assert.That(_domain.Meet(Fact.Unknown, Fact.Of(7, 3)), Is.EqualTo(Fact.Of(7, 3)));
    Assert.That(_domain.Meet(Fact.Unreachable, Fact.Unknown), Is.EqualTo(Fact.Unreachable));
  }

  [Test]
  public void TheLatticeLaws_HoldOnEveryFactWithAModulusOfAtMostTwelve() {
    var violations = 0;
    foreach (var a in SmallFacts)
      foreach (var b in SmallFacts) {
        violations += _domain.Join(a, b) == _domain.Join(b, a) ? 0 : 1;
        violations += _domain.Meet(a, b) == _domain.Meet(b, a) ? 0 : 1;
        violations += _domain.Join(a, _domain.Meet(a, b)) == a ? 0 : 1;
        violations += _domain.Meet(a, _domain.Join(a, b)) == a ? 0 : 1;
        violations += _domain.Implies(a, _domain.Join(a, b)) && _domain.Implies(_domain.Meet(a, b), a) ? 0 : 1;
        foreach (var c in SmallFacts) {
          violations += _domain.Join(a, _domain.Join(b, c)) == _domain.Join(_domain.Join(a, b), c) ? 0 : 1;
          violations += _domain.Meet(a, _domain.Meet(b, c)) == _domain.Meet(_domain.Meet(a, b), c) ? 0 : 1;
        }
      }

    Assert.That(violations, Is.Zero);
  }

  [Test]
  public void JoinAndMeet_AreTheUnionAndIntersectionOfTheMembers() {
    var violations = 0;
    foreach (var a in SmallFacts)
      foreach (var b in SmallFacts) {
        var (join, meet) = (_domain.Join(a, b), _domain.Meet(a, b));
        violations += Members(a).Concat(Members(b)).Count(value => !join.Allows(value));
        violations += Members(a).Intersect(Members(b)).Count(value => !meet.Allows(value));
      }

    Assert.That(violations, Is.Zero);
  }

  [Test]
  public void Implies_IsInclusionOfTheCosets() {
    Assert.That((_domain.Implies(Fact.Of(8, 2), Fact.Of(4, 2)), _domain.Implies(Fact.Of(4, 2), Fact.Of(8, 2))), Is.EqualTo((true, false)));
    Assert.That((_domain.Implies(Fact.Of(8, 2), Fact.Of(4, 1)), _domain.Implies(Fact.Constant(10), Fact.Of(4, 2))), Is.EqualTo((false, true)));
    Assert.That((_domain.Implies(Fact.Of(4, 2), Fact.Constant(2)), _domain.Implies(Fact.Unreachable, Fact.Constant(2))), Is.EqualTo((false, true)));
    Assert.That((_domain.Implies(Fact.Unknown, Fact.Unreachable), _domain.Implies(Fact.Unknown, Fact.Unknown)), Is.EqualTo((false, true)));
  }

  [Test]
  public void Contains_ReadsAnObservedConstantAsUnsigned() {
    Assert.That(_domain.Contains(Fact.Of(8, 7), new IrConst(IrType.I32, -1)), Is.True);
    Assert.That(_domain.Contains(Fact.Of(8, 0), new IrConst(IrType.I32, -1)), Is.False);
    Assert.That(_domain.Contains(Fact.Constant(255), new IrConst(IrType.U8, 255)), Is.True);
    Assert.That(_domain.Contains(Fact.Constant(18446744073709551615), new IrConst(IrType.U64, -1)), Is.True);
    Assert.That((_domain.Contains(Fact.Unknown, new IrConst(IrType.U32, 3)), _domain.Contains(Fact.Unreachable, new IrConst(IrType.U32, 3))), Is.EqualTo((true, false)));
    Assert.That((_domain.Contains(Fact.Unknown, "text"), _domain.Contains(Fact.Of(2, 0), new IrConst(IrType.Bool, 1))), Is.EqualTo((true, false)));
  }

  [Test]
  public void Describe_SaysTheFactInWords() {
    Assert.That(new[] { Fact.Unknown, Fact.Unreachable, Fact.Constant(25), Fact.Of(8, 2) }.Select(fact => fact.ToString()),
      Is.EqualTo(new[] { "unknown", "unreachable", "constant 25", "2 mod 8" }));
  }

  // 3, 5, 6, 7 - the transfer functions

  [Test]
  public void Transfer_ConstantsFold_AndUnknownPropagates() {
    Assert.That(CongruenceTransfer.Wrap(CongruenceTransfer.Add(Fact.Constant(60), Fact.Constant(7)), 6), Is.EqualTo(Fact.Constant(3)));
    Assert.That(CongruenceTransfer.Wrap(CongruenceTransfer.Subtract(Fact.Constant(2), Fact.Constant(5)), 6), Is.EqualTo(Fact.Constant(61)));
    Assert.That(CongruenceTransfer.Multiply(Fact.Constant(6), Fact.Constant(7)), Is.EqualTo(Fact.Constant(42)));
    Assert.That(CongruenceTransfer.Add(Fact.Unknown, Fact.Constant(7)), Is.EqualTo(Fact.Unknown));
    Assert.That(CongruenceTransfer.Multiply(Fact.Unknown, Fact.Unknown), Is.EqualTo(Fact.Unknown));
    Assert.That(CongruenceTransfer.Multiply(Fact.Unknown, Fact.Constant(0)), Is.EqualTo(Fact.Constant(0)));
    Assert.That(CongruenceTransfer.UnsignedRemainder(Fact.Constant(14), 4), Is.EqualTo(Fact.Constant(2)));
    Assert.That(CongruenceTransfer.UnsignedRemainder(Fact.Unknown, 4), Is.EqualTo(Fact.Unknown));
    Assert.That(CongruenceTransfer.Add(Fact.Unreachable, Fact.Constant(1)), Is.EqualTo(Fact.Unreachable));
    Assert.That((CongruenceTransfer.UnsignedRemainder(Fact.Unreachable, 3), CongruenceTransfer.Wrap(Fact.Unreachable, 8)), Is.EqualTo((Fact.Unreachable, Fact.Unreachable)));
  }

  [Test]
  public void Wrap_KeepsThePowerOfTwoPartOfTheModulus() {
    Assert.That(CongruenceTransfer.Wrap(Fact.Of(12, 0), 32), Is.EqualTo(Fact.Of(4, 0)));
    Assert.That(CongruenceTransfer.Wrap(Fact.Of(8, 3), 32), Is.EqualTo(Fact.Of(8, 3)));
    Assert.That(CongruenceTransfer.Wrap(Fact.Of(768, 0), 8), Is.EqualTo(Fact.Constant(0)));
    Assert.That(CongruenceTransfer.Wrap(Fact.Of(6, 1), 8), Is.EqualTo(Fact.Of(2, 1)));
    Assert.That(CongruenceTransfer.Wrap(Fact.Constant(300), 8), Is.EqualTo(Fact.Constant(44)));
    Assert.That(() => CongruenceTransfer.Wrap(Fact.Unknown, 0), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void AndConstant_KnowsTheLowZerosOfTheMask() {
    Assert.That(CongruenceTransfer.AndConstant(32, 0xFFFFFFF8), Is.EqualTo(Fact.Of(8, 0)));
    Assert.That(CongruenceTransfer.AndConstant(32, 0x100000000), Is.EqualTo(Fact.Constant(0)));
    Assert.That(CongruenceTransfer.AndConstant(32, 7), Is.EqualTo(Fact.Unknown));
    Assert.That(() => CongruenceTransfer.AndConstant(0, 1), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void TheArguments_AreChecked() {
    Assert.That(() => CongruenceTransfer.Constant(0, 1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => CongruenceTransfer.ShiftLeft(Fact.Unknown, -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => CongruenceTransfer.UnsignedRemainder(Fact.Unknown, 0), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(CongruenceTransfer.Constant(8, -1), Is.EqualTo(Fact.Constant(255)));
  }

  /// <summary>
  /// 7 - every transfer function at width 6, over every pair of facts with a modulus of at most 12 and every
  /// pair of their members: the mathematical result satisfies the transfer function's fact, the result
  /// modulo 64 satisfies the wrapped fact.
  /// </summary>
  [Test, Category("Slow")]
  public void EveryTransferFunction_IsSoundAtWidthSix() {
    const int width = 6;
    const long modulo = 1 << width;
    var members = SmallFacts.ToDictionary(fact => fact, fact => Members(fact).ToArray());
    var violations = 0;
    var checks = 0L;
    void Check(Fact fact, BigInteger exact) {
      ++checks;
      violations += fact.Allows(exact) ? 0 : 1;
      violations += CongruenceTransfer.Wrap(fact, width).Allows(Fact.Of(modulo, exact).Residue) ? 0 : 1;
    }

    foreach (var a in SmallFacts) {
      foreach (var b in SmallFacts) {
        var (sum, difference, product) = (CongruenceTransfer.Add(a, b), CongruenceTransfer.Subtract(a, b), CongruenceTransfer.Multiply(a, b));
        foreach (var x in members[a])
          foreach (var y in members[b]) {
            Check(sum, x + y);
            Check(difference, x - y);
            Check(product, (BigInteger)x * y);
          }
      }

      for (var k = 0; k < width; ++k) {
        var shifted = CongruenceTransfer.ShiftLeft(a, k);
        foreach (var x in members[a])
          Check(shifted, (BigInteger)x << k);
      }

      for (var c = 1; c <= 12; ++c) {
        var remainder = CongruenceTransfer.UnsignedRemainder(a, c);
        foreach (var x in members[a])
          Check(remainder, x % c);
      }

      for (var narrower = 1; narrower < width; ++narrower) {
        var truncated = CongruenceTransfer.Wrap(a, narrower);
        foreach (var x in members[a])
          violations += truncated.Allows(x & ((1 << narrower) - 1)) ? 0 : 1;
      }
    }

    for (var mask = 0; mask < modulo; ++mask) {
      var masked = CongruenceTransfer.AndConstant(width, mask);
      for (var x = 0; x < modulo; ++x)
        Check(masked, x & mask);
    }

    Assert.That((violations, checks > 1_000_000), Is.EqualTo((0, true)));
  }

}
