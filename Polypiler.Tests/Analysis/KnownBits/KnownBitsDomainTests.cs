using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis.KnownBits;
using Polypiler.Core.IR;
using Bits = Polypiler.Core.Analysis.KnownBits.KnownBits;

namespace Polypiler.Tests.Analysis;

/// <summary>The known-bits fact, its lattice and its transfer functions (#89), exhaustively at small widths.</summary>
[TestFixture]
public sealed class KnownBitsDomainTests {

  private static readonly KnownBitsDomain _domain = KnownBitsDomain.Instance;

  /// <summary>Every fact of a width that knows at least one bit: each bit 0, 1 or unknown.</summary>
  private static List<Bits> Known(int width) {
    var facts = new List<Bits>();
    var count = (int)Math.Pow(3, width);
    for (var code = 0; code < count; ++code) {
      var (zeros, ones, rest) = (BigInteger.Zero, BigInteger.Zero, code);
      for (var bit = 0; bit < width; ++bit, rest /= 3)
        if (rest % 3 == 1)
          zeros |= BigInteger.One << bit;
        else if (rest % 3 == 2)
          ones |= BigInteger.One << bit;
      facts.Add(new Bits(width, zeros, ones));
    }

    return facts;
  }

  /// <summary>Every fact of a width, the one that knows nothing included.</summary>
  private static List<Bits> All(int width) => Known(width);

  /// <summary>The values a fact allows.</summary>
  private static IEnumerable<BigInteger> Members(Bits fact) => Enumerable.Range(0, 1 << fact.Width).Select(value => new BigInteger(value)).Where(fact.Allows);

  private static Bits Of(int width, long zeros, long ones) => new(width, zeros, ones);

  // 8 - lattice laws

  private static IEnumerable<Bits> Lattice() => Known(3).Where(fact => !fact.IsUnknown).Append(Bits.Unknown).Append(Bits.Unreachable);

  [Test]
  public void JoinAndMeet_KeepTheLatticeLaws() {
    var facts = Lattice().ToList();
    foreach (var a in facts)
      foreach (var b in facts) {
        Assert.That(_domain.Join(a, b), Is.EqualTo(_domain.Join(b, a)), $"join {a} {b}");
        Assert.That(_domain.Meet(a, b), Is.EqualTo(_domain.Meet(b, a)), $"meet {a} {b}");
        Assert.That(_domain.Join(a, _domain.Meet(a, b)), Is.EqualTo(a), $"absorption {a} {b}");
        Assert.That(_domain.Meet(a, _domain.Join(a, b)), Is.EqualTo(a), $"absorption {a} {b}");
        Assert.That(_domain.Implies(a, b), Is.EqualTo(_domain.Join(a, b) == b), $"order {a} {b}");
        Assert.That(_domain.Widen(a, b), Is.EqualTo(_domain.Join(a, b)));
        foreach (var c in facts) {
          Assert.That(_domain.Join(_domain.Join(a, b), c), Is.EqualTo(_domain.Join(a, _domain.Join(b, c))));
          Assert.That(_domain.Meet(_domain.Meet(a, b), c), Is.EqualTo(_domain.Meet(a, _domain.Meet(b, c))));
        }
      }

    foreach (var a in facts)
      Assert.That((_domain.Join(a, a), _domain.Meet(a, a)), Is.EqualTo((a, a)));
  }

  [Test]
  public void TheLattice_HasUnknownOnTopAndUnreachableAtTheBottom() {
    var fact = Of(8, 0x0F, 0x30);

    Assert.That((_domain.Unknown, _domain.Unreachable, _domain.Name), Is.EqualTo((Bits.Unknown, Bits.Unreachable, "known-bits")));
    Assert.That((_domain.Join(fact, Bits.Unknown), _domain.Meet(fact, Bits.Unknown)), Is.EqualTo((Bits.Unknown, fact)));
    Assert.That((_domain.Join(fact, Bits.Unreachable), _domain.Meet(fact, Bits.Unreachable)), Is.EqualTo((fact, Bits.Unreachable)));
    Assert.That(_domain.Join(Of(8, 0x01, 0), Of(8, 0, 0x01)), Is.EqualTo(Bits.Unknown));
    Assert.That(_domain.Meet(Of(8, 0x01, 0), Of(8, 0, 0x01)), Is.EqualTo(Bits.Unreachable));
    Assert.That(_domain.Join(Of(8, 0x01, 0), Of(4, 0x01, 0)), Is.EqualTo(Bits.Unknown));
    Assert.That(_domain.Meet(Of(8, 0x01, 0), Of(4, 0x02, 0)), Is.EqualTo(Of(8, 0x01, 0)));
    Assert.That(_domain.Implies(Of(8, 0x01, 0), Of(4, 0x01, 0)), Is.False);
    Assert.That(_domain.Implies(Bits.Unknown, Of(4, 0x01, 0)), Is.False);
    Assert.That(_domain.Implies(Of(4, 0x01, 0), Bits.Unreachable), Is.False);
  }

  // The fact itself

  [Test]
  public void TheFact_AnswersItsQuestions() {
    var digit = Of(8, 0xC0, 0x30);

    Assert.That((digit.MinValue, digit.MaxValue), Is.EqualTo((new BigInteger(0x30), new BigInteger(0x3F))));
    Assert.That((digit.CountMinLeadingZeros, digit.CountMinTrailingZeros, digit.CountMinLeadingOnes), Is.EqualTo((2, 0, 0)));
    Assert.That((digit.AreZero(0xC0), digit.AreZero(0xE0), digit.AreOne(0x30), digit.AreOne(0x38)), Is.EqualTo((true, false, true, false)));
    Assert.That((digit.IsUnknown, digit.IsConstant, digit.IsUnreachable, digit.Known), Is.EqualTo((false, false, false, new BigInteger(0xF0))));
    Assert.That((Of(8, 0x0F, 0xF0).CountMinTrailingZeros, Of(8, 0x0F, 0xF0).CountMinLeadingOnes, Of(8, 0xFF, 0).CountMinLeadingZeros), Is.EqualTo((4, 4, 8)));
    Assert.That(Bits.Constant(8, 0x0F), Is.EqualTo(Of(8, 0xF0, 0x0F)));
    Assert.That(Bits.Constant(8, -1), Is.EqualTo(Of(8, 0, 0xFF)));
    Assert.That((Bits.Constant(8, 7).IsConstant, Bits.None(8).IsUnknown, Bits.None(8).IsConstant), Is.EqualTo((true, true, false)));
    Assert.That((Bits.Unreachable.AreZero(1), Bits.Unreachable.AreOne(1), Bits.Unreachable.Allows(0), Bits.Unreachable.IsConstant), Is.EqualTo((true, true, false, false)));
    Assert.That((digit.Allows(0x35), digit.Allows(0x45), digit.Allows(0x05)), Is.EqualTo((true, false, false)));
    Assert.That((Bits.Mask(0), Bits.Mask(-1), Bits.Mask(4)), Is.EqualTo((BigInteger.Zero, BigInteger.Zero, new BigInteger(15))));
    Assert.That(() => Bits.None(0), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => Bits.Constant(0, 1), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [TestCase(1)]
  [TestCase(128)]
  public void ExtremeWidths_HaveMasksOfThatWidth(int width) {
    var all = Bits.Mask(width);
    var or = KnownBitsTransfer.Or(Bits.None(width), Bits.Constant(width, all));
    var and = KnownBitsTransfer.And(Bits.None(width), Bits.Constant(width, 0));

    Assert.That((or.Ones, or.Zeros, and.Zeros, and.Ones), Is.EqualTo((all, BigInteger.Zero, all, BigInteger.Zero)));
    Assert.That((or.IsConstant, and.IsConstant, Bits.None(width).MaxValue), Is.EqualTo((true, true, all)));
  }

  [Test]
  public void TheFact_IsDescribedByItsMasks() {
    Assert.That(Of(32, 0x0000000F, 0).ToString(), Is.EqualTo("zeros 0x0000000F ones 0x00000000"));
    Assert.That(Of(8, 0xC0, 0x30).ToString(), Is.EqualTo("zeros 0xC0 ones 0x30"));
    Assert.That(Of(1, 0, 1).ToString(), Is.EqualTo("zeros 0x0 ones 0x1"));
    Assert.That((Bits.Unknown.ToString(), Bits.None(8).ToString(), Bits.Unreachable.ToString()), Is.EqualTo(("unknown", "unknown", "unreachable")));
  }

  [Test]
  public void AnObservation_IsAllowedOnlyWhereNoKnownBitContradictsIt() {
    var low = Of(32, 0x3, 0);

    Assert.That((_domain.Contains(low, new IrConst(IrType.U32, 4)), _domain.Contains(low, new IrConst(IrType.U32, 5))), Is.EqualTo((true, false)));
    Assert.That(_domain.Contains(new Bits(64, BigInteger.Zero, BigInteger.One << 63), new IrConst(IrType.U64, long.MinValue)), Is.True);
    Assert.That((_domain.Contains(Bits.Unknown, new IrConst(IrType.U32, 5)), _domain.Contains(Bits.Unreachable, new IrConst(IrType.U32, 5))), Is.EqualTo((true, false)));
    Assert.That((_domain.Contains(Bits.Unknown, "pointer"), _domain.Contains(low, "pointer")), Is.EqualTo((true, false)));
  }

  // 7 - every transfer function is sound for every member of every abstract operand

  private delegate Bits Unary(Bits value);

  private delegate Bits Binary(Bits left, Bits right);

  private static IEnumerable<(string Name, Binary Abstract, Func<BigInteger, BigInteger, BigInteger> Concrete)> Binaries() {
    yield return ("and", KnownBitsTransfer.And, (a, b) => a & b);
    yield return ("or", KnownBitsTransfer.Or, (a, b) => a | b);
    yield return ("xor", KnownBitsTransfer.Xor, (a, b) => a ^ b);
    yield return ("add", KnownBitsTransfer.Add, (a, b) => a + b);
    yield return ("subtract", KnownBitsTransfer.Subtract, (a, b) => a - b);
    yield return ("multiply", KnownBitsTransfer.Multiply, (a, b) => a * b);
  }

  private static IEnumerable<(string Name, Unary Abstract, Func<BigInteger, int, BigInteger[]> Concrete)> Unaries(int width) {
    BigInteger Signed(BigInteger value) => value >= BigInteger.One << (width - 1) ? value - (BigInteger.One << width) : value;
    yield return ("not", KnownBitsTransfer.Not, (a, _) => [~a]);
    yield return ("negate", KnownBitsTransfer.Negate, (a, _) => [-a]);
    yield return ("reverse bits", KnownBitsTransfer.ReverseBits, (a, w) => [Enumerable.Range(0, w).Aggregate(BigInteger.Zero, (r, bit) => (a >> bit).IsEven ? r : r | (BigInteger.One << (w - 1 - bit)))]);
    for (var count = 0; count < width; ++count) {
      var n = count;
      yield return ($"shift left {n}", value => KnownBitsTransfer.ShiftLeft(value, n), (a, _) => [a << n]);
      yield return ($"shift right {n}", value => KnownBitsTransfer.ShiftRightLogical(value, n), (a, _) => [a >> n]);
      yield return ($"arithmetic shift right {n}", value => KnownBitsTransfer.ShiftRightArithmetic(value, n), (a, _) => [Signed(a) >> n]);
      yield return ($"rotate left {n}", value => KnownBitsTransfer.RotateLeft(value, n), (a, w) => [(a << n) | (a >> (w - n))]);
    }

    var amounts = Enumerable.Range(0, width).ToArray();
    yield return ("shift left by any", KnownBitsTransfer.ShiftLeftByAny, (a, _) => [.. amounts.Select(n => a << n)]);
    yield return ("shift right by any", KnownBitsTransfer.ShiftRightLogicalByAny, (a, _) => [.. amounts.Select(n => a >> n)]);
    yield return ("arithmetic shift right by any", KnownBitsTransfer.ShiftRightArithmeticByAny, (a, _) => [.. amounts.Select(n => Signed(a) >> n)]);
    yield return ("truncate", value => KnownBitsTransfer.Truncate(value, width - 1), (a, _) => [a & Bits.Mask(width - 1)]);
    yield return ("zero extend", value => KnownBitsTransfer.ZeroExtend(value, width + 2), (a, _) => [a]);
    yield return ("sign extend", value => KnownBitsTransfer.SignExtend(value, width + 2), (a, _) => [Signed(a)]);
    yield return ("count", _ => KnownBitsTransfer.Count(width, width + 2), (a, w) => [.. Enumerable.Range(0, w + 1).Select(n => new BigInteger(n))]);
  }

  private static int Violations(int width) {
    var facts = All(width);
    var members = facts.ToDictionary(fact => fact, fact => Members(fact).ToArray());
    var violations = 0;
    foreach (var (name, transfer, concrete) in Binaries())
      foreach (var left in facts)
        foreach (var right in facts) {
          var result = transfer(left, right);
          foreach (var a in members[left])
            foreach (var b in members[right])
              if (!result.Allows(concrete(a, b))) {
                ++violations;
                TestContext.Out.WriteLine($"{name}: {left} {right} gives {result}, refuted by {a}, {b}");
              }
        }

    foreach (var (name, transfer, concrete) in Unaries(width))
      foreach (var value in facts) {
        var result = transfer(value);
        foreach (var a in members[value])
          foreach (var output in concrete(a, width))
            if (!result.Allows(output)) {
              ++violations;
              TestContext.Out.WriteLine($"{name}: {value} gives {result}, refuted by {a}");
            }
      }

    return violations;
  }

  [Test]
  public void EveryTransferFunction_IsSoundAtWidthThree() => Assert.That(Violations(3), Is.Zero);

  [Test, Category("Slow")]
  public void EveryTransferFunction_IsSoundAtWidthFour() => Assert.That(Violations(4), Is.Zero);

  [Test]
  public void ReversedBytes_AreSoundOnSampledFactsOfSixteenBits() {
    var random = new Random(89);
    for (var round = 0; round < 500; ++round) {
      var zeros = new BigInteger(random.Next(0, 1 << 16));
      var ones = new BigInteger(random.Next(0, 1 << 16)) & ~zeros;
      var fact = new Bits(16, zeros, ones);
      var value = ones | (new BigInteger(random.Next(0, 1 << 16)) & ~zeros);
      var swapped = ((value & 0xFF) << 8) | (value >> 8);
      Assert.That(KnownBitsTransfer.ReverseBytes(fact).Allows(swapped), Is.True, $"{fact} at {value}");
    }

    Assert.That(KnownBitsTransfer.ReverseBytes(Bits.Constant(32, 0x12345678)), Is.EqualTo(Bits.Constant(32, 0x78563412)));
    Assert.That(() => KnownBitsTransfer.ReverseBytes(Bits.None(12)), Throws.ArgumentException);
  }

  /// <summary>The share of results equal to the best abstraction - the join of every concrete result - recorded, not gated.</summary>
  [Test, Category("Slow")]
  public void TheShareOfOptimalResults_IsRecordedAtWidthFour() {
    var facts = All(4);
    foreach (var (name, transfer, concrete) in Binaries()) {
      var (optimal, total) = (0, 0);
      foreach (var left in facts)
        foreach (var right in facts) {
          var best = Bits.Unreachable;
          foreach (var a in Members(left))
            foreach (var b in Members(right))
              best = _domain.Join(best, Bits.Constant(4, concrete(a, b)));
          ++total;
          var result = transfer(left, right);
          if (_domain.Implies(result, best) && _domain.Implies(best, result))
            ++optimal;
        }

      TestContext.Out.WriteLine($"{name}: {optimal} of {total} results optimal");
      Assert.That(optimal, Is.Positive);
    }
  }

  // 3, 4, 5, 9 - boundaries and intrinsics

  [Test]
  public void ShiftsByTheEdgeCounts_AreTheValueAndOneBit() {
    var any = Bits.None(32);

    Assert.That(KnownBitsTransfer.ShiftLeft(any, 0), Is.EqualTo(any));
    Assert.That(KnownBitsTransfer.ShiftLeft(any, 31), Is.EqualTo(Of(32, 0x7FFFFFFF, 0)));
    Assert.That(KnownBitsTransfer.ShiftLeftByAny(Of(32, 0x3, 0)), Is.EqualTo(Of(32, 0x3, 0)));
    Assert.That(KnownBitsTransfer.ShiftLeftByAny(any), Is.EqualTo(any));
  }

  [Test]
  public void ACarryIntoTheTopBit_LeavesTheBitsItMayReachUnknown() {
    // 0x7F + (x & 1) on u8: 0x7F or 0x80.
    var sum = KnownBitsTransfer.Add(Bits.Constant(8, 0x7F), Of(8, 0xFE, 0));

    Assert.That((sum.Allows(0x7F), sum.Allows(0x80)), Is.EqualTo((true, true)));
    Assert.That(sum.Known, Is.EqualTo(BigInteger.Zero));
    Assert.That(KnownBitsTransfer.Add(Bits.Constant(8, 0xFF), Bits.Constant(8, 1)), Is.EqualTo(Bits.Constant(8, 0)));
    Assert.That(KnownBitsTransfer.Add(Of(8, 0xF0, 0), Bits.Constant(8, 0x10)), Is.EqualTo(Of(8, 0xE0, 0x10)));
  }

  [Test]
  public void AllBitsKnown_IsAConstant() {
    var result = KnownBitsTransfer.And(KnownBitsTransfer.Or(Bits.None(8), Bits.Constant(8, 0xFF)), Bits.Constant(8, 0x0F));

    Assert.That((result.IsConstant, result.MinValue), Is.EqualTo((true, new BigInteger(0x0F))));
  }

  [Test]
  public void Intrinsics_PermuteTheMasksOrBoundTheCount() {
    Assert.That(KnownBitsTransfer.RotateLeft(Of(8, 0x0F, 0x80), 4), Is.EqualTo(Of(8, 0xF0, 0x08)));
    Assert.That(KnownBitsTransfer.ReverseBits(Of(8, 0x01, 0x02)), Is.EqualTo(Of(8, 0x80, 0x40)));
    Assert.That(KnownBitsTransfer.Count(32, 32), Is.EqualTo(Of(32, unchecked((long)0xFFFFFFC0L), 0)));
    Assert.That(KnownBitsTransfer.Count(8, 32), Is.EqualTo(Of(32, unchecked((long)0xFFFFFFF0L), 0)));
    Assert.That(KnownBitsTransfer.Count(64, 4), Is.EqualTo(Of(4, 0, 0)));
    Assert.That(KnownBitsTransfer.Multiply(Bits.Constant(8, 3), Bits.Constant(8, 100)), Is.EqualTo(Bits.Constant(8, 44)));
  }

}
