using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;

namespace Polypiler.Tests.IR.Interpreter;

/// <summary>The values, memory model and schedules of a run (#119).</summary>
[TestFixture]
public sealed class ValueTests {

  [TestCase(-1, "255")]
  [TestCase(0, "0")]
  [TestCase(int.MinValue, "2147483648")]
  [TestCase(int.MaxValue, "2147483647")]
  public void ASignedInteger_HoldsItsTwosComplementPattern(int value, string bits) {
    var number = IrValue.Of(IrType.I32, value);
    Assert.That(number.Number, Is.EqualTo((BigInteger)value));
    Assert.That(number.ToString(), Is.EqualTo(value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    if (value == -1)
      Assert.That(IrValue.Of(IrType.I8, -1).Bits.ToString(), Is.EqualTo(bits));
    else
      Assert.That(number.Bits.ToString(), Is.EqualTo(bits));
  }

  [Test]
  public void TheLimitsOfAType_AreValuesAndOneBeyondIsNot() {
    Assert.That(IrValue.Of(IrType.U8, 255).Bits, Is.EqualTo((BigInteger)255));
    Assert.That(IrValue.Of(IrType.I8, -128).Number, Is.EqualTo((BigInteger)(-128)));
    Assert.That(() => IrValue.Of(IrType.U8, 256), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => IrValue.Of(IrType.U8, -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => IrValue.Of(IrType.I8, 128), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => new IrValue(IrType.U16, 65536), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => new IrValue(IrType.U16, -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(IrValue.Of(ulong.MaxValue).Number, Is.EqualTo((BigInteger)ulong.MaxValue));
    Assert.That(IrValue.Of(IrType.I64, long.MinValue).Number, Is.EqualTo((BigInteger)long.MinValue));
  }

  [Test]
  public void ATruthValue_IsOneBit() {
    Assert.That(IrValue.Of(true), Is.EqualTo(IrValue.Of(IrType.Bool, 1)));
    Assert.That((IrValue.Of(true).ToString(), IrValue.Of(false).ToString()), Is.EqualTo(("true", "false")));
    Assert.That(IrValue.Of(false).Number, Is.EqualTo(BigInteger.Zero));
    Assert.That(() => IrValue.Of(IrType.Bool, 2), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => new IrValue(IrType.Bool, 2), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void AFloatingPointNumber_KeepsItsBits() {
    var nan = BitConverter.Int64BitsToDouble(0x7FF8_0000_0000_0123);
    Assert.That((ulong)IrValue.Of(nan).Bits, Is.EqualTo(0x7FF8_0000_0000_0123UL));
    Assert.That(IrValue.Of(-0.0).Bits, Is.EqualTo((BigInteger)0x8000_0000_0000_0000UL));
    Assert.That(IrValue.Of(-0.0f).Bits, Is.EqualTo((BigInteger)0x8000_0000U));
    Assert.That(IrValue.Of(0.1f).ToString(), Is.EqualTo("0.1"));
    Assert.That(IrValue.Of(0.1).ToString(), Is.EqualTo("0.1"));
    Assert.That(IrValue.Of(1.5f).Float, Is.EqualTo(1.5));
    Assert.That(() => IrValue.Of(1.5).Number, Throws.InvalidOperationException);
    Assert.That(() => IrValue.Of(IrType.I32, 1).Float, Throws.InvalidOperationException);
    Assert.That(() => new IrValue(IrType.F32, BigInteger.One << 32), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void ABigInteger_HoldsItsValue() {
    var big = -(BigInteger.One << 100);
    Assert.That(IrValue.Of(big).Bits, Is.EqualTo(big));
    Assert.That(IrValue.Of(big).Number, Is.EqualTo(big));
    Assert.That(IrValue.Of(big).ToString(), Is.EqualTo(big.ToString()));
  }

  [Test]
  public void AValueOfAnotherKind_IsRefused() {
    Assert.That(IrValue.IsScalar(IrType.String), Is.False);
    Assert.That(IrValue.IsScalar(IrType.Array(IrType.I32)), Is.False);
    Assert.That(() => IrValue.IsScalar(null!), Throws.ArgumentNullException);
    Assert.That(() => new IrValue(null!, 0), Throws.ArgumentNullException);
    Assert.That(() => new IrValue(IrType.String, 0), Throws.ArgumentException);
    Assert.That(() => IrValue.Of(null!, 0), Throws.ArgumentNullException);
    Assert.That(() => IrValue.Of(IrType.F64, 0), Throws.ArgumentException);
  }

  [Test]
  public void TheFlatModel_MapsAddressesBothWays() {
    var flat = FlatMemoryModel.Instance;
    var address = flat.Address(2, 5);
    Assert.That(address, Is.EqualTo((BigInteger)3 * (1L << 32) + 5));
    Assert.That(flat.Locate(address), Is.EqualTo(((long)2, (long)5)));
    Assert.That(flat.Locate(flat.Address(0, (1L << 32) - 1)), Is.EqualTo(((long)0, (1L << 32) - 1)));
    Assert.That(flat.Locate(0), Is.Null);
    Assert.That(flat.Locate(-1), Is.Null);
    Assert.That(flat.Locate((BigInteger)long.MaxValue << 33), Is.Null);
    Assert.That(() => flat.Address(-1, 0), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => flat.Address(0, -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => flat.Address(0, 1L << 32), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void TheOrderedSchedules_RunInOneChunk() {
    Assert.That(Schedules.Ascending.Order(4), Is.EqualTo(new long[] { 0, 1, 2, 3 }));
    Assert.That(Schedules.Descending.Order(4), Is.EqualTo(new long[] { 3, 2, 1, 0 }));
    Assert.That(Schedules.Ascending.Chunks(4), Is.EqualTo(new[] { (0L, 4L) }));
    Assert.That(Schedules.Descending.Chunks(0), Is.Empty);
    Assert.That(Schedules.Ascending.Order(0), Is.Empty);
    Assert.That(() => Schedules.Ascending.Order(-1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => Schedules.Ascending.Chunks(-1), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(100)]
  public void ASeededSchedule_IsAPermutationCutIntoCoveringChunks(int count) {
    var schedule = Schedules.Seeded(42);
    var order = schedule.Order(count);
    Assert.That(order.Order(), Is.EqualTo(Enumerable.Range(0, count).Select(index => (long)index)));
    Assert.That(Schedules.Seeded(42).Order(count), Is.EqualTo(order));
    var chunks = schedule.Chunks(count);
    var next = 0L;
    foreach (var (start, length) in chunks) {
      Assert.That(start, Is.EqualTo(next));
      Assert.That(length, Is.InRange(1, 8));
      next += length;
    }

    Assert.That(next, Is.EqualTo(count));
    Assert.That(() => schedule.Order(-1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => schedule.Chunks(-1), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void TwoSeeds_GiveTwoOrders() => Assert.That(Schedules.Seeded(1).Order(20), Is.Not.EqualTo(Schedules.Seeded(2).Order(20)));

  [Test]
  public void TheDefaults_AreThoseOfTheIssue() {
    var options = InterpreterOptions.Default;
    Assert.That((options.MaxSteps, options.MaxCallDepth), Is.EqualTo((10_000_000L, 10_000)));
    Assert.That(options.MemoryModel, Is.SameAs(FlatMemoryModel.Instance));
    Assert.That(options.ScheduleInEffect, Is.SameAs(Schedules.Ascending));
    Assert.That(options with { Schedule = Schedules.Descending }, Has.Property(nameof(InterpreterOptions.ScheduleInEffect)).SameAs(Schedules.Descending));
  }

}
