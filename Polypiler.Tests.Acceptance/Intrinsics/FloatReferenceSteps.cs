using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Intrinsics;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Intrinsics.Float;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Intrinsics;

/// <summary>
/// The steps of <c>tests/features/intrinsics/int-floatref.feature</c> (#650): the committed vectors of
/// <c>tests/vectors/float</c>, the ULP harness on implementations of the .NET runtime, and the
/// <c>accuracy</c> contract of a floating-point operation.
/// </summary>
[Binding, Scope(Feature = "Reference vectors and ULP harness")]
public sealed class FloatReferenceSteps : IDisposable {

  private VectorFile? _file;
  private VectorRecord? _record;
  private Func<ulong[], ulong>? _implementation;
  private UlpReport? _report;
  private UlpAssertionException? _assertion;
  private string? _path;
  private string? _folder;
  private VectorFileException? _loadFailure;
  private (IrIntrinsicOp Op, IrType Format, string Contract)? _attribute;
  private Diagnostic? _diagnostic;

  private VectorFile File => this._file ?? throw new InvalidOperationException("no vector file was given");

  private UlpReport Report => this._report ?? throw new InvalidOperationException("nothing was measured");

  [Given("^the vector file " + StepText.Quoted + "$")]
  public void VectorFileNamed(string name) => this._file = VectorFile.Load(Path.Combine(VectorFile.Folder, name));

  [Given("^the implementation \"Math\\.(Sqrt|Sin|Exp)\" of the \\.NET runtime$")]
  public void RuntimeImplementation(string method) => this._implementation = UlpHarness.Unary(this.File.Format, method switch {
    "Sqrt" => Math.Sqrt,
    "Sin" => Math.Sin,
    _ => Math.Exp
  });

  [Given("^an implementation that computes sin in f32 and widens the result$")]
  public void SinglePrecisionSine() => this._implementation = operands => BitConverter.DoubleToUInt64Bits(MathF.Sin((float)BitConverter.UInt64BitsToDouble(operands[0])));

  [Given("^an implementation that returns 0\\.0 for the input -0\\.0$")]
  public void UnsignedZero() => this._implementation = operands => {
    var x = BitConverter.UInt64BitsToDouble(operands[0]);
    return x == 0 ? 0UL : BitConverter.DoubleToUInt64Bits(Math.Sin(x));
  };

  [Given("^the vector for (\\w+)\\.(f32|f64) with input (\\S+)$")]
  public void VectorFor(string function, string format, string input) {
    var type = format == "f64" ? IrType.F64 : IrType.F32;
    var bits = UlpHarness.Bits(type, double.Parse(input, CultureInfo.InvariantCulture));
    this._file = VectorFile.Of(function.ToLowerInvariant(), type);
    this._record = this._file.Records.First(record => record.Operands.SequenceEqual([bits]));
  }

  [Given("^the vector file " + StepText.Quoted + " with one \"frac\" digit changed$")]
  public void EditedFile(string name) {
    this._folder = Path.Combine(Path.GetTempPath(), "polypiler-floatref-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(this._folder, "generate"));
    System.IO.File.Copy(Path.Combine(VectorFile.Folder, "generate", VectorFile.ChecksumFile), Path.Combine(this._folder, "generate", VectorFile.ChecksumFile));
    var lines = System.IO.File.ReadAllLines(Path.Combine(VectorFile.Folder, name));
    var index = Array.FindIndex(lines, line => line.Contains(" inexact ", StringComparison.Ordinal));
    var digit = lines[index][^1];
    lines[index] = lines[index][..^1] + (digit == '9' ? '0' : (char)(digit + 1));
    this._path = Path.Combine(this._folder, name);
    System.IO.File.WriteAllText(this._path, string.Join('\n', lines) + "\n");
  }

  [Given("^the operation (\\w+)\\.(f32|f64) with the attribute \"accuracy=([^\"]*)\"$")]
  public void Attribute(string op, string format, string contract)
    => this._attribute = (Enum.Parse<IrIntrinsicOp>(op), format == "f64" ? IrType.F64 : IrType.F32, contract);

  [When("^the harness measures it$")]
  public void Measure() => this._report = UlpHarness.Measure(this.File, this._implementation!);

  [When("^the harness asserts a bound of (\\d+) ULP$")]
  public void AssertBound(int bound) {
    this.Measure();
    try {
      UlpHarness.AssertWithin(this.Report, bound);
    } catch (UlpAssertionException exception) {
      this._assertion = exception;
    }
  }

  [When("^the harness loads it$")]
  public void LoadEdited() {
    try {
      VectorFile.Load(this._path!);
    } catch (VectorFileException exception) {
      this._loadFailure = exception;
    }
  }

  [When("^its accuracy contract is checked$")]
  public void CheckContract() {
    var (op, format, contract) = this._attribute!.Value;
    this._diagnostic = AccuracyContract.Check(op, format, contract);
  }

  [Then("^MaxErrorUlp is at most ([0-9.]+)$")]
  public void MaxErrorAtMost(double bound) => Assert.That(this.Report.MaxErrorUlp, Is.LessThanOrEqualTo(bound), this.Report.ToString());

  [Then("^MisroundedCount is (\\d+)$")]
  public void Misrounded(int count) => Assert.That(this.Report.MisroundedCount, Is.EqualTo(count), this.Report.ToString());

  [Then("^lo is 0x([0-9A-F]+) and hi is 0x([0-9A-F]+)$")]
  public void Neighbours(string low, string high) {
    Assert.That(this._record!.Class, Is.EqualTo(VectorClass.Inexact));
    Assert.That((this._record.Low, this._record.High), Is.EqualTo((Hex(low), Hex(high))));
  }

  [Then("^frac is less than ([0-9.]+)$")]
  public void FractionBelow(double limit) => Assert.That(this._record!.Fraction, Is.GreaterThan(0).And.LessThan(limit));

  [Then("^the assertion fails$")]
  public void AssertionFails() => Assert.That(this._assertion, Is.Not.Null, this.Report.ToString());

  [Then("^the report names the worst input and an error above (\\d+) ULP$")]
  public void WorstInput(double above) {
    var worst = this.Report.WorstInput ?? throw new AssertionException("the report names no input");
    Assert.That(this.Report.MaxErrorUlp, Is.GreaterThan(above));
    Assert.That(this._assertion!.Message, Does.Contain(worst.Input));
  }

  [Then("^SpecialFailures contains the input 0x([0-9A-F]+)$")]
  public void SpecialFailure(string input) => Assert.That(this.Report.HasSpecialFailure(Hex(input)), Is.True, this.Report.ToString());

  [Then("^loading fails with " + StepText.Quoted + "$")]
  public void LoadFails(string message) => Assert.That(this._loadFailure?.Message, Is.EqualTo(message));

  [Then("^it reports (PLY\\d{4}) " + StepText.Quoted + "$")]
  public void Reports(string code, string message) => Assert.That((this._diagnostic?.Code, this._diagnostic?.Message), Is.EqualTo((code, message)));

  [Then("^it reports nothing$")]
  public void ReportsNothing() => Assert.That(this._diagnostic, Is.Null, this._diagnostic?.Message);

  /// <summary>Removes the folder of an edited copy.</summary>
  public void Dispose() {
    if (this._folder is { } folder && Directory.Exists(folder))
      Directory.Delete(folder, true);
  }

  private static ulong Hex(string text) => ulong.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

}
