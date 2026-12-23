using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.FloatDomain;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Analysis;

/// <summary>The fact, the lattice and the transfer functions of the floating-point domain (#347).</summary>
[TestFixture]
public sealed class FloatDomainTests {

  private static readonly FloatDomain _domain = FloatDomain.Instance;

  private static FloatFact Range(double min, double max, bool integral = false) => FloatFact.Of(FloatClasses.Numbers, min, max, integral);

  private static readonly FloatFormat _double = FloatFormat.Double;

  /// <summary>A spread of facts: the special ones, constants of every class, intervals of each sign, with and without a NaN, integral or not.</summary>
  private static IEnumerable<FloatFact> Samples() {
    yield return FloatFact.Unknown;
    yield return FloatFact.Unreachable;
    yield return FloatFact.Of(FloatClass.NaN, null, null, false);
    foreach (var value in new[] { 0.0, -0.0, 1.0, -2.5, double.PositiveInfinity, double.NegativeInfinity, double.Epsilon, 1e300 })
      yield return FloatFact.Constant(value);

    yield return Range(0, 255, true);
    yield return Range(-1, 1);
    yield return Range(-10, -1);
    yield return FloatFact.Of(FloatClass.NaN | FloatClasses.SignClear, 0, null, false);
    yield return FloatFact.Of(FloatClasses.Finite, -3, 3, true);
    yield return FloatFact.Of(FloatClass.PosNormal | FloatClass.NegZero, null, null, false);
  }

  // The fact

  [Test]
  public void TheSpecialFacts_SayWhatTheyAre() {
    Assert.Multiple(() => {
      Assert.That((FloatFact.Unknown.Classes, FloatFact.Unknown.Min, FloatFact.Unknown.Max, FloatFact.Unknown.Integral), Is.EqualTo((FloatClass.All, (double?)null, (double?)null, false)));
      Assert.That((FloatFact.Unknown.IsUnknown, FloatFact.Unknown.IsUnreachable, FloatFact.Unreachable.IsUnreachable, FloatFact.Unreachable.HasNumbers), Is.EqualTo((true, false, true, false)));
      Assert.That((FloatFact.Unknown.CanBeNaN, FloatFact.Unknown.CanBeNegativeZero, FloatFact.Unknown.CanBeNegative, FloatFact.Unknown.IsFinite, FloatFact.Unknown.IsNonNegative), Is.EqualTo((true, true, true, false, false)));
      Assert.That(FloatFact.Domain, Is.SameAs(_domain));
      Assert.That((_domain.Name, _domain.Unknown, _domain.Unreachable), Is.EqualTo(("float-domain", FloatFact.Unknown, FloatFact.Unreachable)));
    });
  }

  [Test]
  public void Normalization_DropsTheClassesTheIntervalExcludes_AndNarrowsTheIntervalToTheSigns() {
    Assert.Multiple(() => {
      Assert.That(FloatFact.Of(FloatClass.All, 0.5, 2, false).Classes, Is.EqualTo(FloatClass.NaN | FloatClass.PosNormal | FloatClass.PosSubnormal));
      Assert.That(FloatFact.Of(FloatClass.All, 0, 0, false).Classes, Is.EqualTo(FloatClass.NaN | FloatClasses.Zero));
      Assert.That(FloatFact.Of(FloatClass.All, null, -1, false).Classes, Is.EqualTo(FloatClass.NaN | FloatClasses.Negative));
      Assert.That(FloatFact.Of(FloatClasses.SignClear, null, null, false), Is.EqualTo(new FloatFact(FloatClasses.SignClear, 0, null, false)));
      Assert.That(FloatFact.Of(FloatClasses.SignSet, null, null, false), Is.EqualTo(new FloatFact(FloatClasses.SignSet, null, 0, false)));
      Assert.That(FloatFact.Of(FloatClass.PosInfinity | FloatClass.NaN, null, null, false), Is.EqualTo(new FloatFact(FloatClass.PosInfinity | FloatClass.NaN, double.PositiveInfinity, null, true)));
      Assert.That(FloatFact.Of(FloatClass.NegInfinity, null, null, false), Is.EqualTo(new FloatFact(FloatClass.NegInfinity, null, double.NegativeInfinity, true)));
      Assert.That(FloatFact.Of(FloatClass.All, 3, 2, false), Is.EqualTo(new FloatFact(FloatClass.NaN, null, null, false)));
      Assert.That(FloatFact.Of(FloatClass.All, double.NaN, double.PositiveInfinity, false), Is.EqualTo(FloatFact.Unknown));
      Assert.That(FloatFact.Of(FloatClass.All, null, double.NegativeInfinity, false), Is.EqualTo(FloatFact.Of(FloatClass.NaN | FloatClass.NegInfinity, null, null, false)));
      Assert.That(FloatFact.Of(FloatClass.All, double.PositiveInfinity, null, false), Is.EqualTo(FloatFact.Of(FloatClass.NaN | FloatClass.PosInfinity, null, null, false)));
      Assert.That(FloatFact.Of(FloatClasses.Finite, -0.5, 0.5, true).Classes, Is.EqualTo(FloatClasses.Zero));
      Assert.That(FloatFact.Of(FloatClasses.Numbers, -0.0, 4, false).Min, Is.EqualTo(0.0).And.Not.Matches<double?>(value => double.IsNegative(value!.Value)));
    });
  }

  [Test]
  public void Constants_KnowTheirClassIntervalAndIntegrality() {
    Assert.Multiple(() => {
      Assert.That(FloatFact.Constant(-0.0), Is.EqualTo(new FloatFact(FloatClass.NegZero, 0, 0, true)));
      Assert.That(FloatFact.Constant(2.5), Is.EqualTo(new FloatFact(FloatClass.PosNormal, 2.5, 2.5, false)));
      Assert.That(FloatFact.Constant(double.NaN), Is.EqualTo(new FloatFact(FloatClass.NaN, null, null, false)));
      Assert.That(FloatFact.Constant(double.Epsilon).Classes, Is.EqualTo(FloatClass.PosSubnormal));
      Assert.That(FloatFact.Constant(1e-40f).Classes, Is.EqualTo(FloatClass.PosSubnormal));
      Assert.That(FloatFact.Constant((double)1e-40f).Classes, Is.EqualTo(FloatClass.PosNormal));
    });
  }

  [Test]
  public void Contains_ChecksClassIntervalAndIntegrality() {
    IrConst Of(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));
    var byteRange = FloatTransfer.FromInteger(0, 255, _double);
    Assert.Multiple(() => {
      Assert.That(_domain.Contains(byteRange, Of(17)), Is.True);
      Assert.That(_domain.Contains(byteRange, Of(17.5)), Is.False);
      Assert.That(_domain.Contains(byteRange, Of(256)), Is.False);
      Assert.That(_domain.Contains(byteRange, Of(-0.0)), Is.False);
      Assert.That(_domain.Contains(byteRange, Of(double.NaN)), Is.False);
      Assert.That(_domain.Contains(FloatFact.Of(FloatClass.NaN | FloatClass.PosInfinity, null, null, true), Of(double.NaN)), Is.True);
      Assert.That(_domain.Contains(FloatFact.Of(FloatClass.PosInfinity, null, null, true), Of(double.PositiveInfinity)), Is.True);
      Assert.That(_domain.Contains(FloatFact.Constant(1e-40f), new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, 1e-40))), Is.True);
      Assert.That(_domain.Contains(byteRange, new IrConst(IrType.U32, 3)), Is.False);
      Assert.That(_domain.Contains(FloatFact.Unknown, new IrConst(IrType.U32, 3)), Is.True);
      Assert.That(_domain.Contains(FloatFact.Unknown, "text"), Is.True);
    });
  }

  [Test]
  public void Describe_NamesClassesIntervalAndIntegrality() {
    Assert.Multiple(() => {
      Assert.That(FloatFact.Unknown.ToString(), Is.EqualTo("unknown"));
      Assert.That(FloatFact.Unreachable.ToString(), Is.EqualTo("unreachable"));
      Assert.That(FloatTransfer.FromInteger(0, 255, _double).ToString(), Is.EqualTo("PosZero|PosNormal in [0, 255] integral"));
      Assert.That(Range(0, 255, true).ToString(), Is.EqualTo("NegZero|PosZero|PosNormal in [0, 255] integral"));
      Assert.That(FloatFact.Of(FloatClass.NaN | FloatClass.NegZero, null, null, false).ToString(), Is.EqualTo("NaN|NegZero in [0, 0] integral"));
      Assert.That(FloatFact.Of(FloatClass.NaN, null, null, false).ToString(), Is.EqualTo("NaN"));
    });
  }

  // The lattice

  [Test]
  public void TheLatticeLaws_HoldOnTheSamples() {
    var samples = Samples().ToList();
    Assert.Multiple(() => {
      foreach (var a in samples) {
        Assert.That(_domain.Join(a, a), Is.EqualTo(a), $"join idempotent {a}");
        Assert.That(_domain.Meet(a, a), Is.EqualTo(a), $"meet idempotent {a}");
        Assert.That(_domain.Join(a, FloatFact.Unreachable), Is.EqualTo(a), $"bottom {a}");
        Assert.That(_domain.Join(a, FloatFact.Unknown), Is.EqualTo(FloatFact.Unknown), $"top {a}");
        Assert.That(_domain.Meet(a, FloatFact.Unknown), Is.EqualTo(a), $"meet top {a}");
        Assert.That((_domain.Implies(FloatFact.Unreachable, a), _domain.Implies(a, FloatFact.Unknown), _domain.Implies(a, a)), Is.EqualTo((true, true, true)), $"order {a}");
        foreach (var b in samples) {
          var join = _domain.Join(a, b);
          var meet = _domain.Meet(a, b);
          Assert.That(join, Is.EqualTo(_domain.Join(b, a)), $"join commutes {a} {b}");
          Assert.That(meet, Is.EqualTo(_domain.Meet(b, a)), $"meet commutes {a} {b}");
          Assert.That((_domain.Implies(a, join), _domain.Implies(b, join)), Is.EqualTo((true, true)), $"join is an upper bound {a} {b}");
          Assert.That((_domain.Implies(meet, a), _domain.Implies(meet, b)), Is.EqualTo((true, true)), $"meet is a lower bound {a} {b}");
          Assert.That(_domain.Implies(join, _domain.Widen(a, join)), Is.True, $"widening is above the join {a} {b}");
          foreach (var c in samples)
            Assert.That(_domain.Join(_domain.Join(a, b), c), Is.EqualTo(_domain.Join(a, _domain.Join(b, c))), $"join associative {a} {b} {c}");
        }
      }
    });
  }

  [Test]
  public void Widening_DropsTheBoundThatMoved() {
    Assert.Multiple(() => {
      Assert.That(_domain.Widen(Range(0, 1, true), Range(0, 2, true)), Is.EqualTo(FloatFact.Of(FloatClasses.Finite, 0, null, true)));
      Assert.That(_domain.Widen(Range(0, 1), Range(-1, 1)), Is.EqualTo(FloatFact.Of(FloatClasses.Finite, null, 1, false)));
      Assert.That(_domain.Widen(Range(0, 1), Range(0, 1)), Is.EqualTo(Range(0, 1)));
      Assert.That(_domain.Widen(FloatFact.Unreachable, Range(0, 1)), Is.EqualTo(Range(0, 1)));
      Assert.That(_domain.Implies(Range(0, 2), Range(0, 1)), Is.False);
      Assert.That(_domain.Implies(Range(0, 1), Range(0, 1, true)), Is.False);
      Assert.That(_domain.Implies(FloatFact.Unknown, Range(0, 1)), Is.False);
    });
  }

  // Transfer functions: the rows of the issue's test design

  [Test]
  public void AByteConverted_IsExactAndIntegral() => Assert.That(FloatTransfer.FromInteger(0, 255, _double), Is.EqualTo(new FloatFact(FloatClass.PosZero | FloatClass.PosNormal, 0, 255, true)));

  [Test]
  public void AnIntegerBoundThatRounds_IsRoundedOutward() {
    var fact = FloatTransfer.FromInteger(long.MinValue, long.MaxValue, _double);
    var single = FloatTransfer.FromInteger(0, 16_777_217, FloatFormat.Single);
    Assert.Multiple(() => {
      Assert.That((fact.Min, fact.Max, fact.Classes), Is.EqualTo(((double?)-9223372036854775808.0, (double?)9223372036854775808.0, FloatClass.NegNormal | FloatClass.PosZero | FloatClass.PosNormal)));
      Assert.That(single.Max, Is.EqualTo(16_777_218));
      Assert.That(FloatTransfer.FromInteger(-16_777_217, -1, FloatFormat.Single).Min, Is.EqualTo(-16_777_218));
      Assert.That(FloatTransfer.FromInteger(BigInteger.One << 200, BigInteger.One << 201, FloatFormat.Single).Classes, Is.EqualTo(FloatClass.PosNormal | FloatClass.PosInfinity));
      Assert.That(FloatTransfer.FromInteger(1, 0, _double), Is.EqualTo(FloatFact.Unreachable));
    });
  }

  [Test]
  public void AProductPastTheLargestNumber_MayBeInfinite() {
    var fact = FloatTransfer.Multiply(Range(1e300, 1e308), FloatFact.Constant(10), _double);
    Assert.That((fact.Classes, fact.Max, fact.Min <= 1e300 * 10 && fact.Min >= Math.BitDecrement(1e300 * 10)), Is.EqualTo((FloatClass.PosNormal | FloatClass.PosInfinity, (double?)null, true)));
  }

  [Test]
  public void AProductBelowTheSmallestNumber_MayBeZeroOrSubnormal() {
    var fact = FloatTransfer.Multiply(Range(1e-320, 1e-310), FloatFact.Constant(1e-10), _double);
    Assert.That(fact.Classes, Is.EqualTo(FloatClass.PosZero | FloatClass.PosSubnormal));
  }

  [Test]
  public void SignedZeros_FollowRoundingToNearest() {
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.Add(FloatFact.Constant(-0.0), FloatFact.Constant(-0.0), _double).Classes, Is.EqualTo(FloatClass.NegZero));
      Assert.That(FloatTransfer.Add(FloatFact.Unknown, FloatFact.Constant(0.0), _double).CanBeNegativeZero, Is.False);
      Assert.That(FloatTransfer.Multiply(FloatFact.Constant(-1), FloatFact.Constant(0.0), _double).Classes, Is.EqualTo(FloatClass.NegZero));
      Assert.That(FloatTransfer.Round(Range(-0.5, -0.5), Math.Ceiling, _double).Classes, Is.EqualTo(FloatClass.NegZero));
    });
  }

  [Test]
  public void ATruncationToSingle_MayOverflowOrUnderflow() {
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.Narrow(FloatFact.Constant(1e39)).Classes, Is.EqualTo(FloatClass.PosInfinity));
      Assert.That(FloatTransfer.Narrow(Range(1e38, 1e39)).Classes, Is.EqualTo(FloatClass.PosNormal | FloatClass.PosInfinity));
      Assert.That(FloatTransfer.Narrow(Range(1e-50, 1e-30)).Classes, Is.EqualTo(FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.PosNormal));
      Assert.That(FloatTransfer.Narrow(FloatFact.Constant(-double.Epsilon)).Classes, Is.EqualTo(FloatClass.NegZero));
      Assert.That(FloatTransfer.Narrow(FloatFact.Of(FloatClass.NaN, null, null, false)).Classes, Is.EqualTo(FloatClass.NaN));
      Assert.That(FloatTransfer.Extend(FloatFact.Constant(1e-40f)), Is.EqualTo(FloatFact.Of(FloatClass.PosNormal, (double)1e-40f, (double)1e-40f, false)));
      Assert.That(FloatTransfer.Extend(FloatFact.Constant(-1e-40f)).Classes, Is.EqualTo(FloatClass.NegNormal));
    });
  }

  [Test]
  public void TheNaNProducingForms_ListNaN() {
    var infinity = FloatFact.Constant(double.PositiveInfinity);
    var zero = FloatFact.Constant(0.0);
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.Subtract(infinity, infinity, _double).Classes, Is.EqualTo(FloatClass.NaN));
      Assert.That(FloatTransfer.Multiply(zero, infinity, _double).Classes, Is.EqualTo(FloatClass.NaN));
      Assert.That(FloatTransfer.Divide(zero, zero, _double).Classes, Is.EqualTo(FloatClass.NaN));
      Assert.That(FloatTransfer.Sqrt(Range(-1, 4), _double).CanBeNaN, Is.True);
      Assert.That(FloatTransfer.Sqrt(Range(0, 4), _double), Is.EqualTo(FloatFact.Of(FloatClasses.Zero | FloatClass.PosSubnormal | FloatClass.PosNormal, 0, 2, false)));
      Assert.That(FloatTransfer.Sqrt(Range(-4, -1), _double).Classes, Is.EqualTo(FloatClass.NaN));
      Assert.That(FloatTransfer.Remainder(Range(-5, 5), zero, _double).Classes, Is.EqualTo(FloatClass.NaN));
    });
  }

  [Test]
  public void ASquare_IsNeverNegative() {
    var square = FloatTransfer.Square(Range(-3, 2), _double);
    Assert.Multiple(() => {
      Assert.That((square.Min, square.Max, square.CanBeNegativeZero, square.CanBeNegative), Is.EqualTo(((double?)0, (double?)9, false, false)));
      Assert.That(FloatTransfer.Square(FloatFact.Of(FloatClass.NaN, null, null, false), _double).Classes, Is.EqualTo(FloatClass.NaN));
      Assert.That(FloatTransfer.Multiply(Range(-3, 2), Range(-3, 2), _double).CanBeNegative, Is.True);
    });
  }

  [Test]
  public void Quotients_HaveAnIntervalOnlyForADivisorClearOfZero() {
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.Divide(Range(1, 2), Range(4, 8), _double), Is.EqualTo(FloatFact.Of(FloatClass.PosNormal, 0.125, 0.5, false)));
      Assert.That(FloatTransfer.Divide(Range(1, 2), Range(-1, 8), _double).Min, Is.Null);
      Assert.That(FloatTransfer.Divide(Range(1, 2), Range(-8, -4), _double).Max, Is.EqualTo(-0.125));
      Assert.That(FloatTransfer.Divide(FloatFact.Constant(1), Range(3, 3), _double), Is.EqualTo(FloatFact.Of(FloatClass.PosNormal, Math.BitDecrement(1.0 / 3), Math.BitIncrement(1.0 / 3), false)).Or.EqualTo(FloatFact.Of(FloatClass.PosNormal, 1.0 / 3, Math.BitIncrement(1.0 / 3), false)).Or.EqualTo(FloatFact.Of(FloatClass.PosNormal, Math.BitDecrement(1.0 / 3), 1.0 / 3, false)));
    });
  }

  [Test]
  public void InexactBounds_AreRoundedOutwardByTheirRemainder() {
    // 0.1 + 0.2 is 0.30000000000000004 rounded up from the exact sum; 1/3 rounds down.
    var sum = FloatTransfer.Add(FloatFact.Constant(0.1), FloatFact.Constant(0.2), _double);
    var third = FloatTransfer.Divide(FloatFact.Constant(1), FloatFact.Constant(3), _double);
    var root = FloatTransfer.Sqrt(FloatFact.Constant(2), _double);
    Assert.Multiple(() => {
      Assert.That((sum.Min, sum.Max), Is.EqualTo(((double?)Math.BitDecrement(0.1 + 0.2), (double?)(0.1 + 0.2))));
      Assert.That((third.Min, third.Max), Is.EqualTo(((double?)(1.0 / 3), (double?)Math.BitIncrement(1.0 / 3))));
      Assert.That(root.Min <= Math.Sqrt(2) && root.Max >= Math.Sqrt(2) && root.Max - root.Min <= Math.BitIncrement(Math.Sqrt(2)) - Math.Sqrt(2), Is.True);
      Assert.That(FloatTransfer.Add(FloatFact.Constant(1), FloatFact.Constant(2), _double), Is.EqualTo(FloatFact.Of(FloatClass.PosNormal, 3, 3, false)));
    });
  }

  [Test]
  public void AbsCopySignAndNegation_PermuteTheClasses() {
    var mixed = FloatFact.Of(FloatClass.NaN | FloatClass.NegNormal | FloatClass.PosZero, -4, 0, true);
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.Abs(mixed), Is.EqualTo(FloatFact.Of(FloatClass.NaN | FloatClass.PosNormal | FloatClass.PosZero, 0, 4, true)));
      Assert.That(FloatTransfer.Abs(Range(2, 3)), Is.EqualTo(Range(2, 3)));
      Assert.That(FloatTransfer.Abs(Range(-3, 2)), Is.EqualTo(Range(-3, 3) with { Classes = FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.PosNormal, Min = 0 }));
      Assert.That(FloatTransfer.Abs(FloatFact.Of(FloatClass.NaN | FloatClass.NegInfinity, null, null, false)).Classes, Is.EqualTo(FloatClass.NaN | FloatClass.PosInfinity));
      Assert.That(FloatTransfer.Negate(mixed), Is.EqualTo(FloatFact.Of(FloatClass.NaN | FloatClass.PosNormal | FloatClass.NegZero, 0, 4, true)));
      Assert.That(FloatTransfer.CopySign(Range(1, 2), FloatFact.Constant(-0.0)), Is.EqualTo(Range(-2, -1)));
      Assert.That(FloatTransfer.CopySign(Range(1, 2), FloatFact.Unknown), Is.EqualTo(FloatFact.Of(FloatClass.NegNormal | FloatClass.NegSubnormal | FloatClass.PosSubnormal | FloatClass.PosNormal, -2, 2, false)));
      Assert.That(FloatTransfer.CopySign(FloatFact.Unreachable, FloatFact.Unknown), Is.EqualTo(FloatFact.Unreachable));
    });
  }

  [Test]
  public void MinMaxAndTheirNumberForms_KeepOrDropNaN() {
    var nan = FloatFact.Of(FloatClass.NaN, null, null, false);
    var maybeNaN = FloatFact.Of(FloatClasses.Numbers | FloatClass.NaN, 0, 10, false);
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.MinMax(Range(0, 10), Range(5, 20), smaller: true), Is.EqualTo(Range(0, 10)));
      Assert.That(FloatTransfer.MinMax(Range(0, 10), Range(5, 20), smaller: false), Is.EqualTo(Range(5, 20)));
      Assert.That(FloatTransfer.MinMax(maybeNaN, Range(5, 20), smaller: true).CanBeNaN, Is.True);
      Assert.That(FloatTransfer.MinMax(nan, Range(5, 20), smaller: true), Is.EqualTo(nan));
      Assert.That(FloatTransfer.MinMax(FloatFact.Unreachable, Range(5, 20), smaller: true), Is.EqualTo(FloatFact.Unreachable));
      Assert.That(FloatTransfer.Either(maybeNaN, Range(5, 20), nanOnlyFromBoth: true).CanBeNaN, Is.False);
      Assert.That(FloatTransfer.Either(maybeNaN, maybeNaN, nanOnlyFromBoth: true).CanBeNaN, Is.True);
      Assert.That(FloatTransfer.Either(maybeNaN, Range(5, 20), nanOnlyFromBoth: false), Is.EqualTo(FloatFact.Of(FloatClasses.Numbers | FloatClass.NaN, 0, 20, false)));
      Assert.That(FloatTransfer.Either(FloatFact.Unreachable, Range(5, 20), nanOnlyFromBoth: false), Is.EqualTo(FloatFact.Unreachable));
    });
  }

  [Test]
  public void Rounding_IsIntegralAndMayGiveNegativeZero() {
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.Round(Range(-0.7, 2.5), Math.Floor, _double), Is.EqualTo(FloatFact.Of(FloatClasses.Numbers, -1, 2, true)));
      Assert.That(FloatTransfer.Round(Range(-0.7, -0.2), Math.Ceiling, _double).Classes, Is.EqualTo(FloatClass.NegZero));
      Assert.That(FloatTransfer.Round(FloatFact.Unknown, Math.Truncate, _double), Is.EqualTo(FloatFact.Of(FloatClass.All & ~FloatClass.NegSubnormal & ~FloatClass.PosSubnormal, null, null, true)));
      Assert.That(FloatTransfer.Round(FloatFact.Of(FloatClass.NaN, null, null, false), Math.Floor, _double).Classes, Is.EqualTo(FloatClass.NaN));
    });
  }

  [Test]
  public void ContractFacts_OfTheExponentials() {
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.NonNegative(FloatFact.Unknown), Is.EqualTo(FloatFact.Of(FloatClass.NaN | FloatClasses.SignClear, 0, null, false)));
      Assert.That(FloatTransfer.NonNegative(Range(0, 1)).CanBeNaN, Is.False);
      Assert.That(FloatTransfer.NonNegative(FloatFact.Unreachable, Range(0, 1)), Is.EqualTo(FloatFact.Unreachable));
    });
  }

  [Test]
  public void Fit_DropsTheSubnormalAndNormalClassesTheIntervalExcludes() {
    var single = FloatFormat.Single;
    Assert.Multiple(() => {
      Assert.That(FloatTransfer.Fit(FloatFact.Of(FloatClasses.Numbers, 1, 2, false), _double).Classes, Is.EqualTo(FloatClass.PosNormal));
      Assert.That(FloatTransfer.Fit(FloatFact.Of(FloatClasses.Numbers, -1e-310, 1e-310, false), _double).Classes, Is.EqualTo(FloatClasses.Zero | FloatClass.NegSubnormal | FloatClass.PosSubnormal));
      Assert.That(FloatTransfer.Fit(FloatFact.Of(FloatClasses.Numbers, -1e-39, -1e-40, false), single).Classes, Is.EqualTo(FloatClass.NegSubnormal));
      Assert.That(FloatTransfer.Fit(FloatFact.Of(FloatClasses.Numbers, 1e300, null, false), single).Classes, Is.EqualTo(FloatClass.PosInfinity));
      Assert.That(FloatTransfer.Fit(FloatFact.Unknown, _double), Is.EqualTo(FloatFact.Unknown));
      Assert.That((FloatFormat.Of(IrType.F32), FloatFormat.Of(IrType.F64)), Is.EqualTo((single, _double)));
      Assert.That((single.MinNormal, single.MaxFinite, _double.MinNormal, _double.MaxFinite), Is.EqualTo(((double)1.17549435E-38f, (double)float.MaxValue, 2.2250738585072014E-308, double.MaxValue)));
    });
  }

  // Soundness of the transfer functions on sampled numbers of both formats

  private static readonly double[] _grid = [
    double.NaN, double.NegativeInfinity, -double.MaxValue, -1e300, -3, -1, -0.5, -2.2250738585072014E-308, -double.Epsilon, -0.0,
    0.0, double.Epsilon, 1e-310, 2.2250738585072014E-308, 1e-300, 0.1, 0.5, 1, 2, 3, 1e10, 1e300, double.MaxValue, double.PositiveInfinity
  ];

  /// <summary>Random facts over the grid: a few grid numbers joined, sometimes with an interval around them.</summary>
  private static FloatFact RandomFact(Random random, bool single, out List<double> members) {
    members = [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => random.Next(5) == 0 ? (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-40, 40)) : _grid[random.Next(_grid.Length)])];
    if (single)
      members = [.. members.Select(value => (double)(float)value)];

    return members.Select(value => single ? FloatFact.Constant((float)value) : FloatFact.Constant(value)).Aggregate(FloatFact.Unreachable, _domain.Join);
  }

  /// <summary>Every member of every pair of random operand facts gives a result the transfer function allows, in binary64 and binary32.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void TheTransferFunctions_AreSoundOnSampledNumbers(bool single) {
    var random = new Random(single ? 347 : 316);
    var format = single ? FloatFormat.Single : _double;
    var type = single ? IrType.F32 : IrType.F64;
    double Exact(double value) => single ? (float)value : value;
    var operations = new (string Name, Func<FloatFact, FloatFact, FloatFact> Fact, Func<double, double, double> Value)[] {
      ("add", (a, b) => FloatTransfer.Add(a, b, format), (a, b) => single ? (float)a + (float)b : a + b),
      ("sub", (a, b) => FloatTransfer.Subtract(a, b, format), (a, b) => single ? (float)a - (float)b : a - b),
      ("mul", (a, b) => FloatTransfer.Multiply(a, b, format), (a, b) => single ? (float)a * (float)b : a * b),
      ("div", (a, b) => FloatTransfer.Divide(a, b, format), (a, b) => single ? (float)a / (float)b : a / b),
      ("rem", (a, b) => FloatTransfer.Remainder(a, b, format), (a, b) => single ? (float)a % (float)b : a % b),
      ("fma", (a, b) => FloatTransfer.FusedMultiplyAdd(a, b, b, format), (a, b) => single ? MathF.FusedMultiplyAdd((float)a, (float)b, (float)b) : Math.FusedMultiplyAdd(a, b, b)),
      ("min", (a, b) => FloatTransfer.MinMax(a, b, true), (a, b) => Math.Min(a, b)),
      ("max", (a, b) => FloatTransfer.MinMax(a, b, false), (a, b) => Math.Max(a, b)),
      ("copysign", FloatTransfer.CopySign, Math.CopySign),
      ("sqrt", (a, _) => FloatTransfer.Sqrt(a, format), (a, _) => single ? MathF.Sqrt((float)a) : Math.Sqrt(a)),
      ("square", (a, _) => FloatTransfer.Square(a, format), (a, _) => single ? (float)a * (float)a : a * a),
      ("abs", (a, _) => FloatTransfer.Abs(a), (a, _) => Math.Abs(a)),
      ("floor", (a, _) => FloatTransfer.Round(a, Math.Floor, format), (a, _) => Math.Floor(a)),
      ("ceiling", (a, _) => FloatTransfer.Round(a, Math.Ceiling, format), (a, _) => Math.Ceiling(a)),
      ("exp", (a, _) => FloatTransfer.NonNegative(a), (a, _) => Math.Exp(a)),
      ("narrow", (a, _) => single ? FloatTransfer.Extend(a) : FloatTransfer.Narrow(a), (a, _) => single ? a : (float)a)
    };
    var failures = new List<string>();
    var checks = 0;
    for (var round = 0; round < 400; ++round) {
      var left = RandomFact(random, single, out var leftMembers);
      var right = RandomFact(random, single, out var rightMembers);
      foreach (var (name, fact, value) in operations) {
        var result = fact(left, right);
        var resultType = name == "narrow" ? single ? IrType.F64 : IrType.F32 : type;
        foreach (var a in leftMembers)
          foreach (var b in rightMembers) {
            var observed = value(Exact(a), Exact(b));
            ++checks;
            if (!result.Allows(new IrConst(resultType, IrOperators.Bits(resultType, observed))))
              failures.Add($"{name}({a:R}, {b:R}) = {observed:R} not in {result} from {left} and {right}");
          }
      }
    }

    Assert.That((checks > 10_000, failures.Take(10)), Is.EqualTo((true, Enumerable.Empty<string>())));
  }

}
