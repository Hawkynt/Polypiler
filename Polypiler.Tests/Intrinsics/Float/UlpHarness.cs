using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Intrinsics.Float;

/// <summary>Thrown when a measured implementation is outside its bound, or two implementations differ.</summary>
internal sealed class UlpAssertionException(string message) : Exception(message);

/// <summary>
/// Measures an implementation of a function against its reference vectors (<c>docs/intrinsics-float-accuracy.md</c>).
/// An inexact record is measured: its reference error is <c>|(c - lo) / (hi - lo) - frac|</c> in ULP of the
/// exact result (ADR 0005), and a result other than the correctly rounded one counts as misrounded. Every
/// other record - a NaN, a signed zero, an infinity, an exact finite value - is compared by its bits, any
/// NaN matching a NaN, and never under a tolerance.
/// </summary>
internal static class UlpHarness {

  /// <summary>Measures an implementation on the committed file of a function in a format.</summary>
  /// <param name="function">The function, such as <c>sin</c>.</param>
  /// <param name="format"><see cref="IrType.F32"/> or <see cref="IrType.F64"/>.</param>
  /// <param name="implementation">Maps the operands' bits to the result's bits.</param>
  /// <returns>The report.</returns>
  public static UlpReport Measure(string function, IrType format, Func<ulong[], ulong> implementation) => Measure(VectorFile.Of(function, format), implementation);

  /// <summary>Measures an implementation on a vector file.</summary>
  /// <param name="file">The vectors.</param>
  /// <param name="implementation">Maps the operands' bits to the result's bits.</param>
  /// <returns>The report.</returns>
  public static UlpReport Measure(VectorFile file, Func<ulong[], ulong> implementation) {
    var format = file.Format;
    var worst = -1.0;
    VectorRecord? worstRecord = null;
    ulong worstActual = 0;
    var misrounded = 0;
    var specials = new List<SpecialFailure>();
    foreach (var record in file.Records) {
      var actual = implementation(record.Operands) & Mask(format);
      if (record.IsSpecial) {
        if (!Same(format, record.Result, actual))
          specials.Add(new(record, actual));
        continue;
      }

      if (actual != record.Result)
        ++misrounded;

      var error = ReferenceError(format, record, actual);
      if (error > worst) {
        (worst, worstRecord, worstActual) = (error, record, actual);
      }
    }

    var groups = file.Records.GroupBy(record => record.Group).ToDictionary(group => group.Key, group => group.Count());
    return new(file.Name, file.Records.Count, Math.Max(worst, 0), worstRecord, worstActual, misrounded, specials, groups);
  }

  /// <summary>
  /// Measures a function of several results, each against its own file: result <c>i</c> of the
  /// implementation against <c>files[i]</c>, on that file's inputs.
  /// </summary>
  /// <param name="files">One file per result, such as <c>sin.f64.txt</c> and <c>cos.f64.txt</c> for a sine-cosine pair.</param>
  /// <param name="implementation">Maps the operands' bits to the bits of every result.</param>
  /// <returns>One report per result.</returns>
  public static IReadOnlyList<UlpReport> Measure(IReadOnlyList<VectorFile> files, Func<ulong[], ulong[]> implementation)
    => [.. files.Select((file, index) => Measure(file, operands => implementation(operands)[index]))];

  /// <summary>Fails unless every special record matched and the maximum error is at most the bound.</summary>
  /// <param name="report">The report.</param>
  /// <param name="boundUlp">The bound in ULP.</param>
  /// <exception cref="UlpAssertionException">A special value differs or the bound is exceeded.</exception>
  public static void AssertWithin(UlpReport report, double boundUlp) {
    var problems = new List<string>();
    if (report.SpecialFailures.Count > 0)
      problems.Add($"{report.SpecialFailures.Count} special values differ, the first: {string.Join("; ", report.SpecialFailures.Take(5))}");
    if (report.MaxErrorUlp > boundUlp)
      problems.Add($"the maximum error {report.MaxErrorUlp.ToString("G6", CultureInfo.InvariantCulture)} ULP at {report.WorstInput} exceeds the bound of {boundUlp.ToString(CultureInfo.InvariantCulture)} ULP");
    if (problems.Count > 0)
      throw new UlpAssertionException($"{report.File}: {string.Join("; ", problems)}");
  }

  /// <summary>Fails unless two implementations return the same bits on every input of a file, any NaN matching a NaN.</summary>
  /// <param name="file">The inputs.</param>
  /// <param name="evaluator">The evaluator, such as the interpreter's.</param>
  /// <param name="helper">The helper a backend emits.</param>
  /// <exception cref="UlpAssertionException">They differ.</exception>
  public static void AssertBitIdentical(VectorFile file, Func<ulong[], ulong> evaluator, Func<ulong[], ulong> helper) {
    var mask = Mask(file.Format);
    var differences = new List<string>();
    foreach (var record in file.Records) {
      var (a, b) = (evaluator(record.Operands) & mask, helper(record.Operands) & mask);
      if (a != b && !(IsNaN(file.Format, a) && IsNaN(file.Format, b)))
        differences.Add($"{record}: evaluator 0x{a.ToString("X", CultureInfo.InvariantCulture)}, helper 0x{b.ToString("X", CultureInfo.InvariantCulture)}");
    }

    if (differences.Count > 0)
      throw new UlpAssertionException($"{file.Name}: {differences.Count} of {file.Records.Count} results differ, the first: {string.Join("; ", differences.Take(10))}");
  }

  /// <summary>
  /// The reference error of a computed value against an inexact record, in ULP of the exact result:
  /// <c>|(c - lo) / (hi - lo) - frac|</c>; infinite for a NaN or an infinity.
  /// </summary>
  public static double ReferenceError(IrType format, VectorRecord record, ulong actual) {
    var computed = Value(format, actual);
    if (!double.IsFinite(computed))
      return double.PositiveInfinity;

    var low = Value(format, record.Low);
    var step = (record.Low & SignBit(format)) != 0 ? -Spacing(format, record.Low) : Spacing(format, record.Low);
    return Math.Abs((computed - low) / step - record.Fraction);
  }

  /// <summary>
  /// The distance from a value to its neighbour away from zero, <c>hi - lo</c>: the smallest subnormal
  /// below the smallest normal, and the spacing of the largest binade at the largest finite value.
  /// </summary>
  /// <param name="format"><see cref="IrType.F32"/> or <see cref="IrType.F64"/>.</param>
  /// <param name="low">The bits of a finite value.</param>
  /// <returns>The spacing, positive.</returns>
  public static double Spacing(IrType format, ulong low) {
    var magnitude = low & ~SignBit(format);
    var high = magnitude + 1;
    return high == InfinityBits(format)
      ? Value(format, magnitude) - Value(format, magnitude - 1)
      : Value(format, high) - Value(format, magnitude);
  }

  /// <summary>Whether two results are the same under the special-value rule: any NaN matches a NaN, otherwise the bits decide.</summary>
  public static bool Same(IrType format, ulong expected, ulong actual) => expected == actual || (IsNaN(format, expected) && IsNaN(format, actual));

  /// <summary>The number the bits of a format stand for.</summary>
  public static double Value(IrType format, ulong bits)
    => format == IrType.F64 ? BitConverter.UInt64BitsToDouble(bits) : BitConverter.UInt32BitsToSingle((uint)bits);

  /// <summary>The bits of a number in a format.</summary>
  public static ulong Bits(IrType format, double value)
    => format == IrType.F64 ? BitConverter.DoubleToUInt64Bits(value) : BitConverter.SingleToUInt32Bits((float)value);

  /// <summary>Whether bits of a format are a NaN.</summary>
  public static bool IsNaN(IrType format, ulong bits) => double.IsNaN(Value(format, bits));

  /// <summary>The sign bit of a format.</summary>
  public static ulong SignBit(IrType format) => format == IrType.F64 ? 1UL << 63 : 1UL << 31;

  /// <summary>The bits of positive infinity in a format.</summary>
  public static ulong InfinityBits(IrType format) => format == IrType.F64 ? 0x7FF0000000000000UL : 0x7F800000UL;

  private static ulong Mask(IrType format) => format == IrType.F64 ? ulong.MaxValue : uint.MaxValue;

  /// <summary>An implementation of one double operand, as bits of a format.</summary>
  public static Func<ulong[], ulong> Unary(IrType format, Func<double, double> function) => operands => Bits(format, function(Value(format, operands[0])));

  /// <summary>An implementation of two double operands, as bits of a format.</summary>
  public static Func<ulong[], ulong> Binary(IrType format, Func<double, double, double> function)
    => operands => Bits(format, function(Value(format, operands[0]), Value(format, operands[1])));

}
