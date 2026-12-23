using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Float.Support;

namespace Polypiler.Tests.Intrinsics.Float;

/// <summary>
/// The vector files of <c>tests/vectors/float</c> and the ULP harness (#650): loading and its checksum,
/// the reference error, the special records, and the harness on the runtime's correctly rounded
/// operations and on the portable implementations.
/// </summary>
[TestFixture]
public sealed class UlpHarnessTests {

  private readonly List<string> _folders = [];

  [TearDown]
  public void RemoveFolders() {
    foreach (var folder in this._folders.Where(Directory.Exists))
      Directory.Delete(folder, true);
    this._folders.Clear();
  }

  /// <summary>Test design 1 and the self-check of the measurements: the runtime's square root and fused multiply-add are correctly rounded.</summary>
  [Test]
  public void RuntimeSquareRoot_AndFusedMultiplyAdd_AreCorrectlyRounded() {
    var reports = new[] {
      UlpHarness.Measure("sqrt", IrType.F64, UlpHarness.Unary(IrType.F64, Math.Sqrt)),
      UlpHarness.Measure("sqrt", IrType.F32, operands => BitConverter.SingleToUInt32Bits(MathF.Sqrt(BitConverter.UInt32BitsToSingle((uint)operands[0])))),
      UlpHarness.Measure("fma", IrType.F64, operands => BitConverter.DoubleToUInt64Bits(Math.FusedMultiplyAdd(F64(operands[0]), F64(operands[1]), F64(operands[2])))),
      UlpHarness.Measure("fma", IrType.F32, operands => BitConverter.SingleToUInt32Bits(MathF.FusedMultiplyAdd(F32(operands[0]), F32(operands[1]), F32(operands[2]))))
    };
    foreach (var report in reports) {
      TestContext.Out.WriteLine(report);
      Assert.That((report.MaxErrorUlp <= 0.5, report.MisroundedCount, report.SpecialFailures.Count), Is.EqualTo((true, 0, 0)), report.ToString());
      UlpHarness.AssertWithin(report, 0.5);
    }
  }

  /// <summary>Test design 2: the record of exp(1) brackets e.</summary>
  [Test]
  public void ExpOfOne_LiesBetweenItsNeighbours() {
    var record = VectorFile.Of("exp", IrType.F64).Records.Single(candidate => candidate.Operands.SequenceEqual([0x3FF0000000000000UL]));
    Assert.That((record.Class, record.Low, record.High), Is.EqualTo((VectorClass.Inexact, 0x4005BF0A8B145769UL, 0x4005BF0A8B14576AUL)));
    Assert.That(record.Fraction, Is.GreaterThan(0).And.LessThan(0.5));
    Assert.That(UlpHarness.ReferenceError(IrType.F64, record, record.Result), Is.EqualTo(record.Fraction));
  }

  /// <summary>Test design 3: the other neighbour of the exact result keeps a bound of 1 ULP; one value further does not.</summary>
  [Test]
  public void OtherNeighbour_PassesOneUlp_AndOneValueFurtherFails() {
    var file = VectorFile.Of("exp", IrType.F64);
    var records = file.Records.GroupBy(record => record.Operands[0]).ToDictionary(group => group.Key, group => group.First());
    var faithful = UlpHarness.Measure(file, operands => Other(records[operands[0]]));
    var further = UlpHarness.Measure(file, operands => Further(records[operands[0]]));

    Assert.That(faithful.MisroundedCount, Is.EqualTo(file.Records.Count(record => !record.IsSpecial)));
    Assert.That(faithful.MaxErrorUlp, Is.GreaterThan(0.5).And.LessThanOrEqualTo(1));
    Assert.DoesNotThrow(() => UlpHarness.AssertWithin(faithful, 1));
    Assert.That(further.MaxErrorUlp, Is.GreaterThan(1));
    Assert.That(() => UlpHarness.AssertWithin(further, 1), Throws.TypeOf<UlpAssertionException>().With.Message.Contains("exceeds the bound of 1 ULP"));
  }

  /// <summary>Test design 4: below the smallest normal the spacing is the smallest subnormal.</summary>
  [Test]
  public void SubnormalResult_HasTheSmallestSubnormalAsSpacing() {
    var low = BitConverter.DoubleToUInt64Bits(Math.Exp(-740));
    Assert.That(low & 0x7FF0000000000000UL, Is.Zero, "exp(-740) is subnormal");
    Assert.That(UlpHarness.Spacing(IrType.F64, low), Is.EqualTo(double.Epsilon));
    Assert.That(UlpHarness.Spacing(IrType.F64, 0), Is.EqualTo(double.Epsilon));
    Assert.That(UlpHarness.Spacing(IrType.F32, 0x80000000UL), Is.EqualTo((double)float.Epsilon));

    var record = new VectorRecord("edge", [0xC087200000000000UL], low, VectorClass.Inexact, low, 0.25, 1);
    Assert.That(UlpHarness.ReferenceError(IrType.F64, record, low + 1), Is.EqualTo(0.75));
  }

  /// <summary>Test design 5: an exact result just below a power of two is measured in the spacing of the lower binade; the largest binade has a spacing at its last value.</summary>
  [Test]
  public void ResultBelowAPowerOfTwo_IsMeasuredInTheLowerBinade() {
    Assert.That(UlpHarness.Spacing(IrType.F64, BitConverter.DoubleToUInt64Bits(Math.BitDecrement(2.0))), Is.EqualTo(Math.ScaleB(1, -52)));
    Assert.That(UlpHarness.Spacing(IrType.F64, BitConverter.DoubleToUInt64Bits(2.0)), Is.EqualTo(Math.ScaleB(1, -51)));
    Assert.That(UlpHarness.Spacing(IrType.F64, BitConverter.DoubleToUInt64Bits(-double.MaxValue)), Is.EqualTo(Math.ScaleB(1, 971)));
    Assert.That(UlpHarness.Spacing(IrType.F32, BitConverter.SingleToUInt32Bits(float.MaxValue)), Is.EqualTo(Math.ScaleB(1, 104)));

    var below = BitConverter.DoubleToUInt64Bits(Math.BitDecrement(2.0));
    var record = new VectorRecord("edge", [0], below, VectorClass.Inexact, below, 0.5, 1);
    Assert.That(UlpHarness.ReferenceError(IrType.F64, record, BitConverter.DoubleToUInt64Bits(2.0)), Is.EqualTo(0.5));
  }

  /// <summary>A negative result: the neighbour away from zero is below, and the error is still the distance in ULP.</summary>
  [Test]
  public void NegativeResult_IsMeasuredAwayFromZero() {
    var low = BitConverter.DoubleToUInt64Bits(-1.0);
    var record = new VectorRecord("core", [0], low, VectorClass.Inexact, low, 0.25, 1);
    Assert.That(UlpHarness.ReferenceError(IrType.F64, record, low), Is.EqualTo(0.25));
    Assert.That(UlpHarness.ReferenceError(IrType.F64, record, low + 1), Is.EqualTo(0.75));
    Assert.That(UlpHarness.ReferenceError(IrType.F64, record, BitConverter.DoubleToUInt64Bits(double.NaN)), Is.EqualTo(double.PositiveInfinity));
    Assert.That(UlpHarness.ReferenceError(IrType.F64, record, BitConverter.DoubleToUInt64Bits(double.NegativeInfinity)), Is.EqualTo(double.PositiveInfinity));
  }

  /// <summary>Test design 6: a file without records is refused; a file of one record is measured.</summary>
  [Test]
  public void EmptyFile_IsRefused_AndASingleRecordIsMeasured() {
    var empty = this.Write("exp.f64.txt", "# exp, f64: no records\n");
    Assert.That(() => VectorFile.Load(empty), Throws.TypeOf<VectorFileException>().With.Message.EqualTo("no vectors in exp.f64.txt"));

    var single = this.Write("exp.f64.txt", "special 3ff0000000000000 4005bf0a8b145769 inexact 4005bf0a8b145769 0.32553074014505833454\n");
    var report = UlpHarness.Measure(VectorFile.Load(single), UlpHarness.Unary(IrType.F64, Math.Exp));
    Assert.That((report.Count, report.Groups["special"], report.WorstInput!.Line), Is.EqualTo((1, 1, 1)));
  }

  /// <summary>Test design 7: a file edited after its checksum was recorded, or not listed at all, is refused.</summary>
  [Test]
  public void EditedOrUnlistedFile_IsRefused() {
    var original = File.ReadAllText(Path.Combine(VectorFile.Folder, "exp.f64.txt"));
    var edited = this.Write("exp.f64.txt", original, original.Replace("0.32553074014505833454", "0.32553074014505833455", StringComparison.Ordinal));
    Assert.That(() => VectorFile.Load(edited), Throws.TypeOf<VectorFileException>().With.Message.EqualTo("vectors.sha256 mismatch for exp.f64.txt"));

    var folder = Path.GetDirectoryName(edited)!;
    File.Copy(Path.Combine(VectorFile.Folder, "sin.f64.txt"), Path.Combine(folder, "unlisted.f64.txt"));
    Assert.That(() => VectorFile.Load(Path.Combine(folder, "unlisted.f64.txt")), Throws.TypeOf<VectorFileException>().With.Message.EqualTo("vectors.sha256 mismatch for unlisted.f64.txt"));
  }

  /// <summary>A malformed line and a file name of no format are refused.</summary>
  [TestCase("exp.f64.txt", "core 3ff0000000000000 4005bf0a8b145769 inexact 4005bf0a8b145769\n", "exp.f64.txt line 1: not")]
  [TestCase("exp.f64.txt", "core 4005bf0a8b145769 maybe\n", "exp.f64.txt line 1: not")]
  [TestCase("exp.f16.txt", "core 3c00 3c00 exact\n", "'exp.f16.txt' is not named")]
  public void MalformedFile_IsRefused(string name, string text, string message)
    => Assert.That(() => VectorFile.Load(this.Write(name, text)), Throws.TypeOf<VectorFileException>().With.Message.StartsWith(message));

  /// <summary>Test design 9: a number where a NaN is exact, and a zero of the wrong sign, are special failures, whatever the bound.</summary>
  [Test]
  public void SpecialViolations_AreListed_AndFailEveryBound() {
    var report = UlpHarness.Measure("sqrt", IrType.F64, UlpHarness.Unary(IrType.F64, x => x < 0 ? 0 : x == 0 ? 0.0 : Math.Sqrt(x)));
    Assert.That(report.HasSpecialFailure(0xBFF0000000000000UL) || report.HasSpecialFailure(0x8000000000000001UL), Is.True, "a NaN expected, a number returned");
    Assert.That(report.HasSpecialFailure(0x8000000000000000UL), Is.True, "-0 expected, +0 returned");
    Assert.That(report.HasSpecialFailure(0x0000000000000000UL), Is.False);
    Assert.That(report.MaxErrorUlp, Is.LessThanOrEqualTo(0.5));
    Assert.That(() => UlpHarness.AssertWithin(report, 1e9), Throws.TypeOf<UlpAssertionException>().With.Message.Contains("special values differ"));
    Assert.That(report.SpecialFailures[0].ToString(), Does.Contain("expected 0x"));
  }

  /// <summary>Any NaN matches a NaN: the payload and the sign of a NaN are not compared.</summary>
  [Test]
  public void AnyNaN_MatchesANaN() {
    Assert.That(UlpHarness.Same(IrType.F64, 0x7FF8000000000000UL, 0xFFF8000000000001UL), Is.True);
    Assert.That(UlpHarness.Same(IrType.F32, 0x7FC00000UL, 0xFFC00001UL), Is.True);
    Assert.That(UlpHarness.Same(IrType.F64, 0x0000000000000000UL, 0x8000000000000000UL), Is.False);
  }

  /// <summary>Test design 10 and the measurement "functions with committed vectors": every file of the checksum list loads, both formats of every function.</summary>
  [Test]
  public void EveryCommittedFile_MatchesItsChecksum_InBothFormats() {
    static bool IsVectorFile(string? name) => name!.EndsWith(".f32.txt", StringComparison.Ordinal) || name.EndsWith(".f64.txt", StringComparison.Ordinal);
    var names = File.ReadLines(Path.Combine(VectorFile.Folder, "generate", VectorFile.ChecksumFile)).Select(line => line[(line.IndexOf("  ./", StringComparison.Ordinal) + 4)..]).Where(IsVectorFile).ToList();
    var files = names.Select(name => VectorFile.Load(Path.Combine(VectorFile.Folder, name))).ToList();
    Assert.That(Directory.GetFiles(VectorFile.Folder, "*.txt").Select(Path.GetFileName).Where(IsVectorFile).Order(StringComparer.Ordinal), Is.EqualTo(names.Order(StringComparer.Ordinal)));
    foreach (var function in FloatImplementations.Functions)
      Assert.That(files.Where(file => file.Function == function.Vectors).Select(file => file.Format.ToString()).Order(StringComparer.Ordinal), Is.EqualTo(new[] { "f32", "f64" }), function.Vectors);
    Assert.That(files.Sum(file => file.Records.Count), Is.GreaterThan(100_000));
  }

  /// <summary>Test design 11: the classes of input are all present and counted.</summary>
  [TestCase("exp", "core", "domain", "edge", "special", "worst")]
  [TestCase("sin", "core", "domain", "reduction", "special", "worst")]
  public void EveryClassOfInput_IsCounted(string function, params string[] groups) {
    var report = UlpHarness.Measure(function, IrType.F64, Portable(function, IrType.F64));
    Assert.That(report.Groups.Keys.Order(StringComparer.Ordinal), Is.EqualTo(groups));
    Assert.That(report.Groups.Values.Sum(), Is.EqualTo(report.Count));
  }

  /// <summary>Test design 13: functions of one and of two operands, and of a pair of results, measured per result.</summary>
  [TestCase("sin")]
  [TestCase("atan2")]
  [TestCase("pow")]
  [TestCase("rootn")]
  public void PortableImplementation_IsCorrectlyRounded(string function) {
    foreach (var format in new[] { IrType.F32, IrType.F64 }) {
      var report = UlpHarness.Measure(function, format, Portable(function, format));
      UlpHarness.AssertWithin(report, 0.5);
      Assert.That(report.MisroundedCount, Is.Zero, report.ToString());
    }
  }

  /// <summary>Test design 13: a function of two results, sine and cosine of one input, each against its own file.</summary>
  [Test]
  public void PairOfResults_IsMeasuredPerResult() {
    var files = new[] { VectorFile.Of("sin", IrType.F64), VectorFile.Of("cos", IrType.F64) };
    var reports = UlpHarness.Measure(files, operands => [(ulong)FloatImplementations.Compiled("Sin", IrType.F64, [(long)operands[0]]), (ulong)FloatImplementations.Compiled("Cos", IrType.F64, [(long)operands[0]])]);
    Assert.That(reports.Select(report => report.File), Is.EqualTo(new[] { "sin.f64.txt", "cos.f64.txt" }));
    foreach (var report in reports)
      UlpHarness.AssertWithin(report, 0.5);

    var swapped = UlpHarness.Measure(files, operands => [(ulong)FloatImplementations.Compiled("Cos", IrType.F64, [(long)operands[0]]), 0]);
    Assert.That(() => UlpHarness.AssertWithin(swapped[0], 1), Throws.TypeOf<UlpAssertionException>());
  }

  /// <summary>The evaluator of the IR and the compiled helper agree bit for bit; the runtime's single-precision sine widened does not.</summary>
  [Test]
  public void EvaluatorAndHelper_AreBitIdentical() {
    var file = VectorFile.Of("sin", IrType.F64);
    Func<ulong[], ulong> evaluator = operands => FloatOperationTable.TryEvaluate(IrIntrinsicOp.Sin, [F64(operands[0])], out var result)
      ? BitConverter.DoubleToUInt64Bits((double)result!)
      : throw new InvalidOperationException("Sin is not evaluated");
    Assert.DoesNotThrow(() => UlpHarness.AssertBitIdentical(file, evaluator, Portable("sin", IrType.F64)));
    Assert.That(() => UlpHarness.AssertBitIdentical(file, evaluator, operands => BitConverter.DoubleToUInt64Bits(MathF.Sin((float)F64(operands[0])))),
      Throws.TypeOf<UlpAssertionException>().With.Message.Contains("results differ"));
  }

  /// <summary>
  /// The measurement "maximum ULP distance of the runtime's native functions": recorded, not gated. The
  /// tolerance decision (ADR 0005) takes these numbers as the native slack; nothing here asserts them.
  /// </summary>
  [Test]
  public void RuntimeFunctions_AreMeasured_ForTheRecord() {
    var natives = new (string Function, Func<double, double> Double, Func<float, float> Single)[] {
      ("sin", Math.Sin, MathF.Sin), ("cos", Math.Cos, MathF.Cos), ("tan", Math.Tan, MathF.Tan),
      ("asin", Math.Asin, MathF.Asin), ("acos", Math.Acos, MathF.Acos), ("atan", Math.Atan, MathF.Atan),
      ("sinh", Math.Sinh, MathF.Sinh), ("cosh", Math.Cosh, MathF.Cosh), ("tanh", Math.Tanh, MathF.Tanh),
      ("asinh", Math.Asinh, MathF.Asinh), ("acosh", Math.Acosh, MathF.Acosh), ("atanh", Math.Atanh, MathF.Atanh),
      ("exp", Math.Exp, MathF.Exp), ("log", Math.Log, MathF.Log), ("log2", Math.Log2, MathF.Log2), ("log10", Math.Log10, MathF.Log10),
      ("cbrt", Math.Cbrt, MathF.Cbrt), ("sqrt", Math.Sqrt, MathF.Sqrt)
    };
    foreach (var (function, @double, single) in natives) {
      var f64 = UlpHarness.Measure(function, IrType.F64, UlpHarness.Unary(IrType.F64, @double));
      var f32 = UlpHarness.Measure(function, IrType.F32, operands => BitConverter.SingleToUInt32Bits(single(F32(operands[0]))));
      TestContext.Out.WriteLine(f64);
      TestContext.Out.WriteLine(f32);
      Assert.That((f64.Count, f32.Count), Is.Not.EqualTo((0, 0)));
    }
  }

  private static double F64(ulong bits) => BitConverter.UInt64BitsToDouble(bits);

  private static float F32(ulong bits) => BitConverter.UInt32BitsToSingle((uint)bits);

  /// <summary>The portable, correctly rounded implementation of a function in a format.</summary>
  private static Func<ulong[], ulong> Portable(string function, IrType format) {
    var method = FloatImplementations.Functions.Single(candidate => candidate.Vectors == function).Method;
    return operands => (ulong)FloatImplementations.Compiled(method, format, [.. operands.Select(operand => (long)operand)]);
  }

  /// <summary>The neighbour of the exact result the correctly rounded one is not.</summary>
  private static ulong Other(VectorRecord record)
    => record.IsSpecial ? record.Result : record.Result == record.Low ? record.High : record.Low;

  /// <summary>One value beyond <see cref="Other"/>, away from the exact result.</summary>
  private static ulong Further(VectorRecord record) {
    if (record.IsSpecial)
      return record.Result;
    if (record.Result == record.Low)
      return record.High + 1;

    return (record.Low & 0x7FFFFFFFFFFFFFFFUL) == 0 ? record.High + 1 : record.Low - 1;
  }

  /// <summary>Writes a vector file and a checksum list into a fresh folder: the list records the checksum of <paramref name="text"/>, the file holds <paramref name="written"/> when given.</summary>
  private string Write(string name, string text, string? written = null) {
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-ulp-" + Guid.NewGuid().ToString("N"));
    this._folders.Add(folder);
    Directory.CreateDirectory(Path.Combine(folder, "generate"));
    var listed = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    File.WriteAllText(Path.Combine(folder, "generate", VectorFile.ChecksumFile), $"{listed}  ./{name}\n");
    var path = Path.Combine(folder, name);
    File.WriteAllText(path, written ?? text);
    return path;
  }

}
