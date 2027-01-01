using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Tests.Support;
using Polypiler.Tests.Tooling.Toolchains;
using Polypiler.Tooling;
using Polypiler.Tooling.Cost;
using CostValue = Polypiler.Core.Optimize.Cost.Cost;

namespace Polypiler.Tests.Tooling.Cost;

/// <summary>
/// <c>polypiler-tooling cost derive</c> (#2201): the rule <c>round(10 × (t − t_loop) / (t_add − t_loop))</c>, at
/// least 1 and half away from zero, on the fixed report <c>tests/fixtures/optimize/cost/report-sample.json</c>
/// (rows 7 to 9 of the test design), and every report it refuses without writing a file.
/// </summary>
[TestFixture]
public sealed class CostDerivationTests {

  private const string SamplePath = "tests/fixtures/optimize/cost/report-sample.json";

  private static string Sample => DocumentationChecks.ReadLf(SamplePath);

  private static TargetCostProfile Derived(string json) => TargetCostProfile.Parse(CostDerivation.Derive(json, SamplePath, "fixture/sample"), "cost.yaml");

  // The scenario of the feature: (2.0 − 0.25) / (1.0 − 0.25) × 10 = 23.3.
  [Test]
  public void Sample_RotateLeftSequence_HasLatency23() {
    var profile = Derived(Sample);
    Assert.That(profile.Operations[OperationKey.Parse("RotateLeft.u32")].Sequence, Is.EqualTo(new CostValue(23, 54)));
  }

  // Row 7: a form not slower than the empty loop costs the floor, 1.
  [Test]
  public void FormAsFastAsTheEmptyLoop_HasLatency1()
    => Assert.That(Derived(Sample).Operations[OperationKey.Parse("RotateLeft.u32")].Helper, Is.EqualTo(new HelperForm(new(1, 18), new(0, 101))));

  // Row 8: (1.9375 − 0.25) / 0.75 = 2.25 exactly, which rounds half away from zero to 23; the allocations are copied.
  [Test]
  public void RatioAtAHalf_RoundsAwayFromZero()
    => Assert.That(Derived(Sample).Operations[OperationKey.Parse("Multiply.u64")].Native, Is.EqualTo(new CostValue(23, 25, 0, 2)));

  [TestCase(0.0, 1L)]
  [TestCase(-0.5, 1L)]
  [TestCase(0.05, 1L)]
  [TestCase(0.15, 2L)]
  [TestCase(1.0, 10L)]
  [TestCase(2.24, 22L)]
  [TestCase(2.25, 23L)]
  [TestCase(2.35, 24L)]
  public void Latency_IsTenTimesTheRatio_AtLeast1(double ratio, long latency) => Assert.That(CostDerivation.Latency(ratio), Is.EqualTo(latency));

  [Test]
  public void Sample_CitesTheReportAndPricesDefaultAndLoopFromIt() {
    var profile = Derived(Sample);
    Assert.That(profile.Source, Is.EqualTo(new CostSource(CostSourceKind.Measured, SamplePath, "none", "no machine: the times are made up for the derivation tests of #2201", "none", null)));
    // default: Add.u32 itself; loop: 10 × 8 × 0.25 / 0.75 = 26.7.
    Assert.That((profile.Name, profile.UnknownTripCount, profile.Default, profile.LoopOverhead), Is.EqualTo(("sample", 16L, new CostValue(10, 15), 27L)));
  }

  [Test]
  public void RatiosOfSeveralLaunches_TakeTheirMedian() {
    var json = Sample.Replace("\"launches\": [\n", "\"launches\": [\n"
      + "    { \"loop\": 0.5, \"forms\": { \"Add.u32\": { \"native\": 1.5 }, \"RotateLeft.u32\": { \"sequence\": 3.5, \"helper\": 0.5 }, \"Multiply.u64\": { \"native\": 1.5 } } },\n"
      + "    { \"loop\": 0.0, \"forms\": { \"Add.u32\": { \"native\": 1.0 }, \"RotateLeft.u32\": { \"sequence\": 9.0, \"helper\": 0.0 }, \"Multiply.u64\": { \"native\": 1.0 } } },\n", StringComparison.Ordinal);
    // Ratios 3.0, 9.0 and 2.33: the median is 3.0.
    Assert.That(Derived(json).Operations[OperationKey.Parse("RotateLeft.u32")].Sequence, Is.EqualTo(new CostValue(30, 54)));
    Assert.That(CostDerivation.Median([4.0, 1.0, 3.0, 2.0]), Is.EqualTo(2.5));
  }

  // Row 9.
  [TestCase("\"Add.u32\": { \"native\": 1.0 }, ", "", "report 'tests/fixtures/optimize/cost/report-sample.json': launch 1 has no time of Add.u32, which every latency is relative to")]
  [TestCase("\"native\": 1.0 }, \"Rotate", "\"native\": 0.25 }, \"Rotate", "report 'tests/fixtures/optimize/cost/report-sample.json': launch 1: Add.u32 (0.25 ns) is not slower than the empty loop (0.25 ns)")]
  [TestCase("\"native\": 1.0 }, \"Rotate", "\"native\": 0.125 }, \"Rotate", "report 'tests/fixtures/optimize/cost/report-sample.json': launch 1: Add.u32 (0.125 ns) is not slower than the empty loop (0.25 ns)")]
  [TestCase("\"sequence\": 2.0, ", "", "report 'tests/fixtures/optimize/cost/report-sample.json': launch 1 has no time of RotateLeft.u32 sequence")]
  [TestCase("{ \"loop\": 0.25, ", "{ ", "report 'tests/fixtures/optimize/cost/report-sample.json': launch 1 has no time of the empty loop")]
  [TestCase("\"profile\": \"sample\"", "\"profile\": \"es5\"", "report 'tests/fixtures/optimize/cost/report-sample.json': it measures 'fixture/es5', not 'fixture/sample'")]
  [TestCase("\"unroll\": 8, ", "", "report 'tests/fixtures/optimize/cost/report-sample.json': method.unroll is missing")]
  [TestCase("\"run\": \"none\"", "\"run\": \"\"", "report 'tests/fixtures/optimize/cost/report-sample.json': run: a non-empty string is required")]
  [TestCase("\"sequence\": { \"size\": 54", "\"sequence\": { \"size\": -54", "report 'tests/fixtures/optimize/cost/report-sample.json': forms.RotateLeft.u32.sequence.size: a non-negative integer is required")]
  [TestCase("\"sequence\": { \"size\": 54", "\"unrolled\": { \"size\": 54", "report 'tests/fixtures/optimize/cost/report-sample.json': forms.RotateLeft.u32.unrolled: not a form (native, sequence, helper)")]
  [TestCase("\"call\": { \"size\": 18, \"allocations\": 0 }, ", "", "report 'tests/fixtures/optimize/cost/report-sample.json': forms.RotateLeft.u32.helper.call is missing")]
  [TestCase("\"Multiply.u64\": {\n      \"native\"", "\"Multiply.u64\": 3, \"x\": {\n      \"native\"", "report 'tests/fixtures/optimize/cost/report-sample.json': forms.Multiply.u64: an object is required")]
  public void ReportWithoutAUsableBaseline_IsRefused(string text, string replacement, string message) {
    var json = Sample.Replace(text, replacement, StringComparison.Ordinal);
    Assert.That(json, Is.Not.EqualTo(Sample), "the test changes the report");
    Assert.That(Assert.Throws<CostReportException>(() => CostDerivation.Derive(json, SamplePath, "fixture/sample"))!.Message, Is.EqualTo(message));
  }

  [TestCase("[]", "an object is required")]
  [TestCase("{", "not valid JSON: ")]
  [TestCase("{ \"language\": \"fixture\", \"profile\": \"sample\", \"method\": { \"unroll\": 8 }, \"launches\": [] }", "launches: a non-empty list is required")]
  [TestCase("{ \"language\": \"fixture\", \"profile\": \"sample\", \"method\": { \"unroll\": 8 }, \"launches\": [ { \"loop\": 0, \"forms\": { \"Add.u32\": { \"native\": 1 } } } ], \"forms\": [] }", "forms: an object is required")]
  public void MalformedReport_IsRefused(string json, string problem)
    => Assert.That(Assert.Throws<CostReportException>(() => CostDerivation.Derive(json, "r.json", "fixture/sample"))!.Message, Does.StartWith($"report 'r.json': {problem}"));

  [Test]
  public void Derive_RefusesNull() {
    Assert.Throws<ArgumentNullException>(() => CostDerivation.Derive(null!, "r", "a/b"));
    Assert.Throws<ArgumentNullException>(() => CostDerivation.Derive("{}", null!, "a/b"));
    Assert.Throws<ArgumentNullException>(() => CostDerivation.Derive("{}", "r", null!));
    Assert.Throws<ArgumentNullException>(() => CostDerivation.Median(null!));
    Assert.Throws<ArgumentException>(() => CostDerivation.Median([]));
  }

  // ---------------------------------------------------------------- the command

  private static (int ExitCode, string Output, string Error) Run(string directory, params string[] args) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = new CostCommand(directory).Run(args, output, error);
    return (exitCode, output.ToString(), error.ToString());
  }

  [Test]
  public void Command_WritesTheProfileCitingTheReportAsNamed() {
    using var folder = new ScratchFolder();
    File.WriteAllText(folder.File("docs/sample.json"), Sample);
    var (exitCode, output, error) = Run(folder.Path, "derive", "--report", "docs/sample.json", "--profile", "fixture/sample", "--out", "spec/cost.yaml");
    Assert.That((exitCode, output.Trim(), error), Is.EqualTo((Program.Success, "spec/cost.yaml", "")));
    Assert.That(File.ReadAllText(Path.Combine(folder.Path, "spec/cost.yaml")), Is.EqualTo(CostDerivation.Derive(Sample, "docs/sample.json", "fixture/sample")));
  }

  [Test]
  public void Command_OfAReportWithoutBaseline_WritesNoFile() {
    using var folder = new ScratchFolder();
    File.WriteAllText(folder.File("r.json"), Sample.Replace("\"Add.u32\": { \"native\": 1.0 }, ", "", StringComparison.Ordinal));
    var (exitCode, output, error) = Run(folder.Path, "derive", "--report", "r.json", "--profile", "fixture/sample", "--out", "cost.yaml");
    Assert.That((exitCode, output), Is.EqualTo((Program.Failure, "")));
    Assert.That(error.Trim(), Is.EqualTo("polypiler-tooling: report 'r.json': launch 1 has no time of Add.u32, which every latency is relative to"));
    Assert.That(File.Exists(Path.Combine(folder.Path, "cost.yaml")), Is.False);
  }

  [Test]
  public void Command_OfAReportThatDoesNotExist_Fails() {
    using var folder = new ScratchFolder();
    var (exitCode, _, error) = Run(folder.Path, "derive", "--report", "absent.json", "--profile", "fixture/sample", "--out", "cost.yaml");
    Assert.That(exitCode, Is.EqualTo(Program.Failure));
    Assert.That(error, Does.StartWith("polypiler-tooling: report 'absent.json' cannot be read: "));
  }

  [Test]
  public void Command_ThatCannotWriteItsFile_Fails() {
    using var folder = new ScratchFolder();
    File.WriteAllText(folder.File("r.json"), Sample);
    folder.Folder("taken/cost.yaml");
    var (exitCode, _, error) = Run(folder.Path, "derive", "--report", "r.json", "--profile", "fixture/sample", "--out", "taken/cost.yaml");
    Assert.That(exitCode, Is.EqualTo(Program.Failure));
    Assert.That(error, Does.StartWith("polypiler-tooling: 'taken/cost.yaml' cannot be written: "));
  }

  [TestCase(new string[0], "unknown sub-verb")]
  [TestCase(new[] { "measure" }, "unknown sub-verb 'measure'")]
  [TestCase(new[] { "derive", "--report" }, "option '--report' requires a value")]
  [TestCase(new[] { "derive", "--rounds", "3" }, "unknown option '--rounds'")]
  [TestCase(new[] { "derive", "--out", "a", "--out", "b" }, "option '--out' is given more than once")]
  [TestCase(new[] { "derive", "--report", "r.json", "--out", "c.yaml" }, "cost derive needs '--report <json>', '--profile <language>/<profile>' and '--out <cost.yaml>'")]
  public void Command_WithAWrongCommandLine_IsAUsageError(string[] args, string problem) {
    var (exitCode, output, error) = Run(Path.GetTempPath(), args);
    Assert.That((exitCode, output), Is.EqualTo((Program.UsageError, "")));
    Assert.That(error, Does.StartWith($"polypiler-tooling: {problem}.").And.Contain("usage: polypiler-tooling cost derive --report <json> --profile <language>/<profile> --out <cost.yaml>"));
  }

  [Test]
  public void Program_DispatchesTheVerb() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(Program.Run(["cost"], output, error), Is.EqualTo(Program.UsageError));
    Assert.That(error.ToString(), Does.StartWith("polypiler-tooling: unknown sub-verb."));
  }

  [Test]
  public void Command_RefusesNullArguments() {
    var command = new CostCommand();
    Assert.Throws<ArgumentNullException>(() => command.Run(null!, TextWriter.Null, TextWriter.Null));
    Assert.Throws<ArgumentNullException>(() => command.Run([], null!, TextWriter.Null));
    Assert.Throws<ArgumentNullException>(() => command.Run([], TextWriter.Null, null!));
  }

}
