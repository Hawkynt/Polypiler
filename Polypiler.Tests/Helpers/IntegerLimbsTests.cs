using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Helpers;

/// <summary>
/// The test design of #2233: the limb library of the runtime (<c>Polypiler.Core.IR/Helpers/Runtime</c>),
/// run as .NET at the limb widths 8 and 4, against .NET's own arithmetic as the oracle. Every pair of
/// 8-bit operands (16 bits of input) for the sum, difference and product; the shift counts 0, the limb
/// width less one, the limb width, the type width less one, the type width and beyond; the traps; and
/// random pairs drawn with the seed 75 at 32 and at 64 bits.
/// </summary>
[TestFixture]
public sealed class IntegerLimbsTests {

  private static readonly byte[] _widths = [8, 4];

  /// <summary>Every limb width the library takes; the random pairs run at each.</summary>
  private static readonly byte[] _allWidths = [8, 4, 2, 1];

  private static readonly uint[] _edges32 = [0, 1, 2, 3, 0x7F, 0x80, 0xFF, 0x100, 0xFFFF, 0x10000, 0x7FFFFFFF, 0x80000000, 0x80000001, 0xFFFFFFFE, 0xFFFFFFFF, 0x12345678, 0x00010001, 10];

  private static readonly ulong[] _edges64 = [
    0, 1, 2, 3, 0xFF, 0x100, 0xFFFFFFFF, 0x100000000, 0x7FFFFFFFFFFFFFFF, 0x8000000000000000, 0x8000000000000001,
    0xFFFFFFFFFFFFFFFE, 0xFFFFFFFFFFFFFFFF, 0x123456789ABCDEF0, 0x0000000100000001, 10
  ];

  /// <summary>Test design #1: the rows of the outline of the feature.</summary>
  [Test]
  public void TheOutlineRows_AgreeWithDotNet([ValueSource(nameof(_widths))] byte width) {
    Assert.Multiple(() => {
      Assert.That(HelperOperations.AddLimbs32(0xFFFFFFFF, 1, width), Is.EqualTo(0u));
      Assert.That(HelperOperations.MultiplyLimbs32(0x00010001, 0x00010001, width), Is.EqualTo(0x00020001u));
      Assert.That(HelperOperations.DivideUnsignedLimbs32(0xFFFFFFFF, 0x10, width), Is.EqualTo(0x0FFFFFFFu));
    });
  }

  /// <summary>The bytes of the fast slice of the byte and 16-bit checks: the limb and the sign boundaries.</summary>
  private static readonly int[] _sliceBytes = [0, 1, 2, 3, 7, 8, 15, 16, 0x7E, 0x7F, 0x80, 0x81, 0xF0, 0xFE, 0xFF];

  /// <summary>
  /// Test design #4: every pair of 8-bit operands, at 32 and at 64 bits, zero- and sign-extended. Under
  /// the coverage collector the 65 536 pairs take minutes; the fast tier runs the slice below.
  /// </summary>
  [Test, Category("Slow"), Category("Exhaustive")]
  public void EveryPairOfBytes_AgreesWithDotNet([ValueSource(nameof(_widths))] byte width)
    => PairsOfBytes(Enumerable.Range(0, 256).ToArray(), width);

  /// <summary>Test design #4 on a slice: every pair of the boundary bytes.</summary>
  [Test]
  public void BoundaryPairsOfBytes_AgreeWithDotNet([ValueSource(nameof(_widths))] byte width) => PairsOfBytes(_sliceBytes, width);

  private static void PairsOfBytes(int[] bytes, byte width) {
    foreach (var a in bytes)
      foreach (var b in bytes) {
        Check32((uint)a, (uint)b, width);
        Check32((uint)(sbyte)a, (uint)(sbyte)b, width);
        Check64((ulong)a, (ulong)b, width);
        Check64((ulong)(sbyte)a, (ulong)(sbyte)b, width);
      }
  }

  /// <summary>Every 16-bit value against itself, its neighbour and the edges: the unary operations and the order.</summary>
  [Test, Category("Slow"), Category("Exhaustive")]
  public void Every16BitValue_AgreesWithDotNet([ValueSource(nameof(_widths))] byte width) => SixteenBitValues(Enumerable.Range(0, 0x10000), width);

  /// <summary>The 16-bit check on a slice: every value whose bytes are both boundary bytes.</summary>
  [Test]
  public void Boundary16BitValues_AgreeWithDotNet([ValueSource(nameof(_widths))] byte width)
    => SixteenBitValues(from high in _sliceBytes from low in _sliceBytes select high << 8 | low, width);

  private static void SixteenBitValues(IEnumerable<int> values, byte width) {
    foreach (var value in values) {
      var (narrow, wide) = ((uint)value, (ulong)value);
      Assert.That(HelperOperations.NegateLimbs32(narrow, width), Is.EqualTo(unchecked(0u - narrow)));
      Assert.That(HelperOperations.NotLimbs32(narrow, width), Is.EqualTo(~narrow));
      Assert.That(HelperOperations.NegateLimbs64(wide, width), Is.EqualTo(unchecked(0UL - wide)));
      Assert.That(HelperOperations.NotLimbs64(wide, width), Is.EqualTo(~wide));
      Assert.That(HelperOperations.SignExtendLimbs32(narrow, 16, width), Is.EqualTo((uint)(short)value));
      Assert.That(HelperOperations.SignExtendLimbs64(wide, 16, width), Is.EqualTo((ulong)(short)value));
      Assert.That(HelperOperations.SignExtendLimbs64(narrow & 0xFF, 8, width), Is.EqualTo((ulong)(sbyte)value));
      Check32(narrow, (uint)(value * 40503), width);
      Check64(wide << 24, (ulong)value * 0x9E3779B97F4A7C15UL, width);
    }
  }

  /// <summary>Test design #5: shift counts at the limb and the type boundaries, masked as the IR masks them.</summary>
  [Test]
  public void ShiftCounts_AreMaskedAsTheIRMasksThem([ValueSource(nameof(_widths))] byte width) {
    int[] counts = [0, 1, width - 1, width, width + 1, 7, 8, 9, 15, 16, 31, 32, 33, 63, 64, 65, 127, 128, 255];
    foreach (var count in counts) {
      foreach (var value in _edges32) {
        Assert.That(HelperOperations.ShiftLeftLimbs32(value, (byte)count, width), Is.EqualTo(value << count), $"{value:X} << {count}");
        Assert.That(HelperOperations.ShiftRightLogicalLimbs32(value, (byte)count, width), Is.EqualTo(value >> count), $"{value:X} >>> {count}");
        Assert.That(HelperOperations.ShiftRightArithmeticLimbs32(value, (byte)count, width), Is.EqualTo((uint)((int)value >> count)), $"{value:X} >> {count}");
      }

      foreach (var value in _edges64) {
        Assert.That(HelperOperations.ShiftLeftLimbs64(value, (byte)count, width), Is.EqualTo(value << count), $"{value:X} << {count}");
        Assert.That(HelperOperations.ShiftRightLogicalLimbs64(value, (byte)count, width), Is.EqualTo(value >> count), $"{value:X} >>> {count}");
        Assert.That(HelperOperations.ShiftRightArithmeticLimbs64(value, (byte)count, width), Is.EqualTo((ulong)((long)value >> count)), $"{value:X} >> {count}");
      }
    }
  }

  /// <summary>The edges against each other: every operation, the traps included.</summary>
  [Test]
  public void Edges_AgreeWithDotNet([ValueSource(nameof(_widths))] byte width) {
    foreach (var a in _edges32)
      foreach (var b in _edges32)
        Check32(a, b, width);
    foreach (var a in _edges64)
      foreach (var b in _edges64)
        Check64(a, b, width);
  }

  /// <summary>Test design #2 and #3: a zero divisor traps with a division by zero, the smallest value by -1 with an overflow.</summary>
  [Test]
  public void Division_TrapsAsTheIRTraps([ValueSource(nameof(_widths))] byte width) {
    Assert.Multiple(() => {
      Assert.That(() => HelperOperations.DivideUnsignedLimbs32(5, 0, width), Throws.TypeOf<DivideByZeroException>());
      Assert.That(() => HelperOperations.RemainderSignedLimbs32(5, 0, width), Throws.TypeOf<DivideByZeroException>());
      Assert.That(() => HelperOperations.DivideSignedLimbs64(5, 0, width), Throws.TypeOf<DivideByZeroException>());
      Assert.That(() => HelperOperations.DivideSignedLimbs32(0x80000000, 0xFFFFFFFF, width), Throws.TypeOf<OverflowException>());
      Assert.That(() => HelperOperations.RemainderSignedLimbs32(0x80000000, 0xFFFFFFFF, width), Throws.TypeOf<OverflowException>());
      Assert.That(() => HelperOperations.DivideSignedLimbs64(0x8000000000000000, ulong.MaxValue, width), Throws.TypeOf<OverflowException>());
      Assert.That(HelperOperations.DivideSignedLimbs32(0x80000000, 1, width), Is.EqualTo(0x80000000u));
      Assert.That(HelperOperations.DivideSignedLimbs32(0x80000001, 0xFFFFFFFF, width), Is.EqualTo(0x7FFFFFFFu));
    });
  }

  /// <summary>Test design #6: random pairs with the seed 75, every operation at 32 and at 64 bits, at every limb width.</summary>
  [Test]
  public void RandomPairs_AgreeWithDotNet([ValueSource(nameof(_allWidths))] byte width)
    // A product or quotient of n limbs takes n^2 steps: fewer pairs where the limbs are narrower.
    => Random(width, width switch { >= 4 => 2_000, 2 => 300, _ => 100 });

  /// <summary>Test design #6 at the size of the issue: 1 000 000 random pairs with the seed 75 at 32 and at 64 bits.</summary>
  [Test, Category("Slow"), Category("Exhaustive")]
  public void AMillionRandomPairs_AgreeWithDotNet([ValueSource(nameof(_widths))] byte width) => Random(width, 1_000_000);

  [Test]
  public void LimbMask_SetsTheLowestBitsOfTheWidth() {
    Assert.That(HelperOperations.LimbMask(1), Is.EqualTo(1));
    Assert.That(HelperOperations.LimbMask(4), Is.EqualTo(0x0F));
    Assert.That(HelperOperations.LimbMask(8), Is.EqualTo(0xFF));
  }

  [Test]
  public void LimbProductHigh_IsTheUpperLimbOfTheProduct([Values(1, 2, 4, 8)] int width) {
    var mask = (1 << width) - 1;
    for (var a = 0; a <= mask; a++)
      for (var b = 0; b <= mask; b++)
        Assert.That(HelperOperations.LimbProductHigh((byte)a, (byte)b, (byte)width), Is.EqualTo((a * b) >> width), $"{a} * {b}");
  }

  [Test]
  public void LimbProductLow_IsTheLowerLimbOfTheProduct([Values(1, 2, 4, 8)] int width) {
    var mask = (1 << width) - 1;
    for (var a = 0; a <= mask; a++)
      for (var b = 0; b <= mask; b++)
        Assert.That(HelperOperations.LimbProductLow((byte)a, (byte)b, (byte)width), Is.EqualTo((a * b) & mask), $"{a} * {b}");
  }

  [Test]
  public void DivideBytes_IsTheQuotientAndRemainderOfEveryPair() {
    for (var a = 0; a < 256; a++) {
      for (var b = 1; b < 256; b++) {
        Assert.That(HelperOperations.DivideBytes((byte)a, (byte)b), Is.EqualTo(a / b), $"{a} / {b}");
        Assert.That(HelperOperations.RemainderBytes((byte)a, (byte)b), Is.EqualTo(a % b), $"{a} % {b}");
      }

      Assert.That(() => HelperOperations.DivideBytes((byte)a, 0), Throws.TypeOf<DivideByZeroException>());
    }
  }

  /// <summary>The limb access the helpers build on: a position outside the type or a width outside 1 to 8 reads 0 and writes nothing.</summary>
  [Test]
  public void LimbAccess_IsTotal() {
    Assert.Multiple(() => {
      Assert.That(HelperOperations.IntrinsicLimb32(0x12345678, 8, 8), Is.EqualTo(0x56));
      Assert.That(HelperOperations.IntrinsicLimb32(0x12345678, 28, 8), Is.EqualTo(0x01), "bits above the type read 0");
      Assert.That(HelperOperations.IntrinsicLimb32(0x12345678, 32, 8), Is.EqualTo(0));
      Assert.That(HelperOperations.IntrinsicLimb32(0x12345678, -1, 8), Is.EqualTo(0));
      Assert.That(HelperOperations.IntrinsicLimb32(0x12345678, 0, 9), Is.EqualTo(0));
      Assert.That(HelperOperations.IntrinsicLimb64(0x123456789ABCDEF0, 60, 4), Is.EqualTo(0x1));
      Assert.That(HelperOperations.IntrinsicLimb64(0x123456789ABCDEF0, 64, 4), Is.EqualTo(0));
      Assert.That(HelperOperations.IntrinsicLimb64(0x123456789ABCDEF0, 0, 0), Is.EqualTo(0));
      Assert.That(HelperOperations.IntrinsicWithLimb32(0x12345678, 8, 8, 0xAB), Is.EqualTo(0x1234AB78u));
      Assert.That(HelperOperations.IntrinsicWithLimb32(0x12345678, 28, 8, 0xFF), Is.EqualTo(0xF2345678u), "bits above the type are dropped");
      Assert.That(HelperOperations.IntrinsicWithLimb32(0x12345678, 32, 8, 0xFF), Is.EqualTo(0x12345678u));
      Assert.That(HelperOperations.IntrinsicWithLimb32(0x12345678, 0, 0, 0xFF), Is.EqualTo(0x12345678u));
      Assert.That(HelperOperations.IntrinsicWithLimb64(0, 60, 4, 0xFF), Is.EqualTo(0xF000000000000000UL));
      Assert.That(HelperOperations.IntrinsicWithLimb64(5, -4, 4, 0xFF), Is.EqualTo(5UL));
      Assert.That(HelperOperations.IntrinsicWithLimb64(5, 0, 9, 0xFF), Is.EqualTo(5UL));
    });
  }

  private static void Random(byte width, int count) {
    var random = new Random(75);
    for (var index = 0; index < count; index++) {
      Check32((uint)random.NextInt64(0, 1L << 32), (uint)random.NextInt64(0, 1L << 32), width);
      Check64((ulong)random.NextInt64(long.MinValue, long.MaxValue), (ulong)random.NextInt64(long.MinValue, long.MaxValue), width);
    }
  }

  /// <summary>Every binary operation of the library on two 32-bit patterns against .NET's.</summary>
  private static void Check32(uint a, uint b, byte width) {
    var (x, y) = ((int)a, (int)b);
    Same(HelperOperations.AddLimbs32(a, b, width), unchecked(a + b), "add", a, b);
    Same(HelperOperations.SubtractLimbs32(a, b, width), unchecked(a - b), "sub", a, b);
    Same(HelperOperations.MultiplyLimbs32(a, b, width), unchecked(a * b), "mul", a, b);
    Same(HelperOperations.AndLimbs32(a, b, width), a & b, "and", a, b);
    Same(HelperOperations.OrLimbs32(a, b, width), a | b, "or", a, b);
    Same(HelperOperations.XorLimbs32(a, b, width), a ^ b, "xor", a, b);
    Same(HelperOperations.CompareLimbs32(a, b, false, width), (byte)(a.CompareTo(b) + 1), "compare", a, b);
    Same(HelperOperations.CompareLimbs32(a, b, true, width), (byte)(x.CompareTo(y) + 1), "compare signed", a, b);
    Same(HelperOperations.EqualLimbs32(a, b, width), a == b, "equal", a, b);
    Same(HelperOperations.OrderLimbs32(a, b, false, width), a.CompareTo(b), "order", a, b);
    Same(HelperOperations.OrderLimbs32(a, b, true, width), x.CompareTo(y), "order signed", a, b);
    Same(Outcome(() => HelperOperations.DivideUnsignedLimbs32(a, b, width)), Outcome(() => a / b), "div", a, b);
    Same(Outcome(() => HelperOperations.RemainderUnsignedLimbs32(a, b, width)), Outcome(() => a % b), "rem", a, b);
    Same(Outcome(() => HelperOperations.DivideSignedLimbs32(a, b, width)), Outcome(() => (uint)Divided(x, y)), "sdiv", a, b);
    Same(Outcome(() => HelperOperations.RemainderSignedLimbs32(a, b, width)), Outcome(() => (uint)Remainder(x, y)), "srem", a, b);
    Same(Outcome(() => HelperOperations.AddCheckedUnsignedLimbs32(a, b, width)), Outcome(() => checked(a + b)), "add checked", a, b);
    Same(Outcome(() => HelperOperations.AddCheckedSignedLimbs32(a, b, width)), Outcome(() => (uint)checked(x + y)), "add checked signed", a, b);
    Same(Outcome(() => HelperOperations.SubtractCheckedUnsignedLimbs32(a, b, width)), Outcome(() => checked(a - b)), "sub checked", a, b);
    Same(Outcome(() => HelperOperations.SubtractCheckedSignedLimbs32(a, b, width)), Outcome(() => (uint)checked(x - y)), "sub checked signed", a, b);
    Same(Outcome(() => HelperOperations.MultiplyCheckedUnsignedLimbs32(a, b, width)), Outcome(() => checked(a * b)), "mul checked", a, b);
    Same(Outcome(() => HelperOperations.MultiplyCheckedSignedLimbs32(a, b, width)), Outcome(() => (uint)checked(x * y)), "mul checked signed", a, b);
    var count = (byte)b;
    Same(HelperOperations.ShiftLeftLimbs32(a, count, width), a << count, "shl", a, b);
    Same(HelperOperations.ShiftRightLogicalLimbs32(a, count, width), a >> count, "shr", a, b);
    Same(HelperOperations.ShiftRightArithmeticLimbs32(a, count, width), (uint)(x >> count), "sar", a, b);
  }

  /// <summary>Every binary operation of the library on two 64-bit patterns against .NET's.</summary>
  private static void Check64(ulong a, ulong b, byte width) {
    var (x, y) = ((long)a, (long)b);
    Same(HelperOperations.AddLimbs64(a, b, width), unchecked(a + b), "add", a, b);
    Same(HelperOperations.SubtractLimbs64(a, b, width), unchecked(a - b), "sub", a, b);
    Same(HelperOperations.MultiplyLimbs64(a, b, width), unchecked(a * b), "mul", a, b);
    Same(HelperOperations.AndLimbs64(a, b, width), a & b, "and", a, b);
    Same(HelperOperations.OrLimbs64(a, b, width), a | b, "or", a, b);
    Same(HelperOperations.XorLimbs64(a, b, width), a ^ b, "xor", a, b);
    Same(HelperOperations.CompareLimbs64(a, b, false, width), (byte)(a.CompareTo(b) + 1), "compare", a, b);
    Same(HelperOperations.CompareLimbs64(a, b, true, width), (byte)(x.CompareTo(y) + 1), "compare signed", a, b);
    Same(HelperOperations.EqualLimbs64(a, b, width), a == b, "equal", a, b);
    Same(HelperOperations.OrderLimbs64(a, b, false, width), a.CompareTo(b), "order", a, b);
    Same(HelperOperations.OrderLimbs64(a, b, true, width), x.CompareTo(y), "order signed", a, b);
    Same(Outcome(() => HelperOperations.DivideUnsignedLimbs64(a, b, width)), Outcome(() => a / b), "div", a, b);
    Same(Outcome(() => HelperOperations.RemainderUnsignedLimbs64(a, b, width)), Outcome(() => a % b), "rem", a, b);
    Same(Outcome(() => HelperOperations.DivideSignedLimbs64(a, b, width)), Outcome(() => (ulong)Divided(x, y)), "sdiv", a, b);
    Same(Outcome(() => HelperOperations.RemainderSignedLimbs64(a, b, width)), Outcome(() => (ulong)Remainder(x, y)), "srem", a, b);
    Same(Outcome(() => HelperOperations.AddCheckedUnsignedLimbs64(a, b, width)), Outcome(() => checked(a + b)), "add checked", a, b);
    Same(Outcome(() => HelperOperations.AddCheckedSignedLimbs64(a, b, width)), Outcome(() => (ulong)checked(x + y)), "add checked signed", a, b);
    Same(Outcome(() => HelperOperations.SubtractCheckedUnsignedLimbs64(a, b, width)), Outcome(() => checked(a - b)), "sub checked", a, b);
    Same(Outcome(() => HelperOperations.SubtractCheckedSignedLimbs64(a, b, width)), Outcome(() => (ulong)checked(x - y)), "sub checked signed", a, b);
    Same(Outcome(() => HelperOperations.MultiplyCheckedUnsignedLimbs64(a, b, width)), Outcome(() => checked(a * b)), "mul checked", a, b);
    Same(Outcome(() => HelperOperations.MultiplyCheckedSignedLimbs64(a, b, width)), Outcome(() => (ulong)checked(x * y)), "mul checked signed", a, b);
    var count = (byte)b;
    Same(HelperOperations.ShiftLeftLimbs64(a, count, width), a << count, "shl", a, b);
    Same(HelperOperations.ShiftRightLogicalLimbs64(a, count, width), a >> count, "shr", a, b);
    Same(HelperOperations.ShiftRightArithmeticLimbs64(a, count, width), (ulong)(x >> count), "sar", a, b);
  }

  /// <summary>The quotient of the IR: the smallest value by -1 traps with an overflow, as .NET's does.</summary>
  private static long Divided(long x, long y) => y == -1 && x == long.MinValue ? throw new OverflowException() : x / y;

  private static int Divided(int x, int y) => y == -1 && x == int.MinValue ? throw new OverflowException() : x / y;

  private static long Remainder(long x, long y) => y == -1 && x == long.MinValue ? throw new OverflowException() : x % y;

  private static int Remainder(int x, int y) => y == -1 && x == int.MinValue ? throw new OverflowException() : x % y;

  /// <summary>The value, or the class of the exception the computation ends with.</summary>
  private static string Outcome<T>(Func<T> compute) {
    try {
      return Convert.ToString(compute(), System.Globalization.CultureInfo.InvariantCulture)!;
    } catch (Exception exception) when (exception is OverflowException or DivideByZeroException) {
      return "throws " + exception.GetType().Name;
    }
  }

  private static void Same<T>(T actual, T expected, string op, ulong a, ulong b) {
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
      Assert.Fail($"{op}(0x{a:X}, 0x{b:X}): {actual}, .NET {expected}");
  }

}
