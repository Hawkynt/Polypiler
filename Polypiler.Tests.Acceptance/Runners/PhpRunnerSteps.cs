using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Verification.Running.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>The steps of <c>tests/features/infra/infra-run-php.feature</c>, on the fixtures of <c>tests/fixtures/php/runner</c>.</summary>
[Binding, Scope(Feature = "PHP toolchain runner")]
public sealed class PhpRunnerSteps : IDisposable {

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-php-steps-");
  private readonly Recorder _recorder = new();
  private string _file = "";
  private string _signature = "";
  private RunLimits? _limits;
  private VectorFile? _vectors;
  private ComparisonReport? _report;
  private CompileResult? _compiled;
  private IReadOnlyList<byte[]>? _images;
  private IReadOnlyList<string>? _lines;
  private IReadOnlyList<CallOutcome>? _outcomes;
  private IReadOnlyList<Diagnostic>? _failure;
  private readonly Dictionary<string, string> _recorded = new(StringComparer.Ordinal);
  private TestReport? _tests;

  public void Dispose() => this._workspace.Delete(true);

  /// <summary>Runs the plans with the real runner and keeps each, so that a step can say what was started.</summary>
  private sealed class Recorder : ICrossLanguageRunner {

    public ICrossLanguageRunner? Inner { get; set; }

    public ConcurrentQueue<RunPlan> Plans { get; } = new();

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      this.Plans.Enqueue(plan);
      return this.Inner!.RunAsync(plan, cancellationToken);
    }

  }

  private PhpRunner Runner {
    get {
      new RequiresToolchainAttribute(PhpRunner.Toolchain).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));
      this._recorder.Inner ??= PhpRunnerCaseTests.CrossRunner();
      return new(this._recorder, this._workspace.FullName, null, this._limits, PhpRunnerCaseTests.Extensions);
    }
  }

  private RunnerInput Input(string export, string signature) => PhpRunnerCaseTests.FixtureInput(this._file, export, signature);

  private static byte[] Image(IEnumerable<string> values) => [.. values.SelectMany(value => BitConverter.GetBytes(long.Parse(value.Trim(), System.Globalization.CultureInfo.InvariantCulture)))];

  [Given("^the file ([a-z-]+\\.php) containing " + StepText.Quoted + "$")]
  public void File(string file, string text) {
    this._file = file;
    Assert.That(System.IO.File.ReadAllText(Path.Combine(PhpRunnerCaseTests.Fixtures, file)), Does.Contain(text));
  }

  [Given("^the file ([a-z-]+\\.php) containing " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void File(string file, string first, string second) {
    this.File(file, first);
    this.File(file, second);
  }

  [Given(@"^the signature (\(.*\) -> .+)$")]
  public void Signature(string signature) => this._signature = signature.Replace("i64,", "i64 in,", StringComparison.Ordinal).Replace("i64)", "i64 in)", StringComparison.Ordinal);

  private void Execute(string export, IReadOnlyList<byte[]> images) {
    var runner = this.Runner;
    var input = this.Input(export, this._signature);
    var built = runner.Compile(input);
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", built.Diagnostics));
    this._images = images;
    this._outcomes = runner.ExecuteFunction(built.Directory, export, input.Signature, images);
    this._lines = [.. this._outcomes.Select(NodeRunnerCaseTests.Outcome)];
  }

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + @" with the input images of \((.+?)\), \((.+?)\) and \((.+?)\)$")]
  public void ThreeImages(string export, string first, string second, string third)
    => this.Execute(export, [.. new[] { first, second, third }.Select(tuple => Image(tuple.Split(',')))]);

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + @" with the input images of \((-?\d+)\) and \((-?\d+)\)$")]
  public void TwoImages(string export, string first, string second)
    => this.Execute(export, [Image(first.Split(',')), Image(second.Split(','))]);

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + " with one empty input image$")]
  public void OneEmptyImage(string export) {
    this._signature = "() -> i64";
    this._failure = Assert.Throws<LanguageRunnerException>(() => this.Execute(export, [[]]))!.Diagnostics;
  }

  [Then("^the driver prints exactly the lines " + StepText.Quoted + ", " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void Lines(string first, string second, string third) => Assert.That(this._lines, Is.EqualTo(new[] { first, second, third }));

  [Then("^the driver prints exactly the lines " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void Lines(string first, string second) => Assert.That(this._lines, Is.EqualTo(new[] { first, second }));

  [Then("^ExecuteFunction returns two output images and one outcome with the trap class (.+), in that order$")]
  public void Outcomes(string trap) {
    Assert.That(this._outcomes, Has.Count.EqualTo(3));
    Assert.That((this._outcomes![0].Trap, this._outcomes[1].Trap, this._outcomes[2].Trap), Is.EqualTo(((TrapClass?)null, (TrapClass?)null, TrapClass.Parse(trap))));
  }

  [Then("^the input image of the first call is " + StepText.Quoted + "$")]
  public void FirstInput(string image) => Assert.That(Convert.ToHexStringLower(this._images![0]), Is.EqualTo(image));

  private static VectorFile Vectors(string export, string signature, string input) {
    var parsed = NodeRunnerCaseTests.Signature(signature);
    var parameters = parsed.Parameters.Select(parameter => new { name = parameter.Name, type = parameter.Type.ToString(), mode = parameter.Mode == ParameterMode.In ? "in" : "inout" });
    return VectorFile.Parse(JsonSerializer.Serialize(new {
      schema = 1, fixture = "php/runner/bytes",
      provenance = new { kind = "published", source = "PHP manual, strrev and references", detail = "recorded", generatedBy = "hand" },
      export, signature = new { parameters, result = parsed.Result?.ToString() ?? "void" },
      vectors = new[] { new { name = "one", input = new { hex = input } } }
    }), "bytes.vectors.json");
  }

  private void Record(string export, string signature, string image) {
    var vectors = Vectors(export, signature, image);
    var recorded = this.Runner.Record(this.Input(export, signature), vectors);
    this._recorded[export] = Convert.ToHexStringLower(recorded.Vectors.Single().Expected!);
  }

  [When("^Record is executed for (h) with the input image " + StepText.Quoted + " and for (inc) with the signature (.+) and the input image " + StepText.Quoted + "$")]
  public void Record(string first, string firstImage, string second, string signature, string secondImage) {
    this.Record(first, "(s: bytes in) -> bytes", firstImage);
    this.Record(second, signature, secondImage);
  }

  [Then("^the recorded output image of ([a-z]+) is " + StepText.Quoted + "$")]
  public void Recorded(string export, string image) => Assert.That(this._recorded[export], Is.EqualTo(image));

  [Given(@"^mod.php and the vector file mismatch.vectors.json expecting f\(-7, 3\) = 2$")]
  public void MismatchFixture() {
    this._file = "mod.php";
    this._signature = "(a: i64 in, b: i64 in) -> i64";
    this._vectors = VectorFile.Load(Path.Combine(PhpRunnerCaseTests.Fixtures, "mismatch.vectors.json"));
  }

  [When("^RunVectors is executed$")]
  public void RunVectors() => this._report = this.Runner.RunVectors(this.Input(this._vectors!.Export!, this._signature), this._vectors);

  [Then(@"^the operation fails with the diagnostics (PLY\d{4}) and (PLY\d{4}) " + StepText.Quoted + "$")]
  public void Mismatch(string comparer, string detail, string message) {
    var diagnostics = PhpRunner.Explain(this._report!, this._vectors!);
    Assert.That(this._report!.Verified, Is.False);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { comparer, detail }));
    Assert.That(diagnostics[1].Message, Is.EqualTo(message));
  }

  [Then(@"^the report lists (\d+) vectors passed$")]
  public void Passed(int passed) => Assert.That(this._report!.Passed, Is.EqualTo(passed));

  [When("^Compile is executed$")]
  public void Compile() => this._compiled = this.Runner.Compile(this.Input("f", "() -> i64"));

  [Then(@"^the operation fails with the diagnostics (PLY\d{4}) and (PLY\d{4})$")]
  public void Rejected(string build, string rejection)
    => Assert.That(this._compiled!.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { build, rejection }));

  [Then("^the run outcome is BuildFailed and no driver process was started$")]
  public void NoDriver() {
    Assert.That(this._compiled!.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(Directory.Exists(this._compiled.Directory), Is.False);
    Assert.That(this._recorder.Plans.SelectMany(plan => plan.Steps).SelectMany(step => step.Arguments), Does.Not.Contain(PhpDriverGenerator.FileName));
  }

  [Given(@"^a wall-time limit of (\d+) seconds$")]
  public void WallTime(int seconds) => this._limits = RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(seconds));

  [Then(@"^the operation fails with diagnostic (PLY\d{4})$")]
  public void FailsWith(string code) => Assert.That(this._failure!.Select(diagnostic => diagnostic.Code), Does.Contain(code));

  [Then("^no outcome is returned for any call$")]
  public void NoOutcome() => Assert.That(this._outcomes, Is.Null);

  [Given("^the package sample-package with two tests of which one fails$")]
  public void Package() {
    foreach (var key in new[] { PhpRunner.ComposerToolchain, PhpRunner.PhpUnit })
      new RequiresToolchainAttribute(key).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));
  }

  [When("^RunTests is executed$")]
  public void RunTests() => this._tests = this.Runner.RunTests(Path.Combine(PhpRunnerCaseTests.Fixtures, "sample-package"));

  [Then(@"^the TestReport has Total (\d+), Passed (\d+) and Failed (\d+) and the operation carries diagnostic (PLY\d{4}) " + StepText.Quoted + "$")]
  public void TestReport(int total, int passed, int failed, string code, string message) {
    Assert.That((this._tests!.Total, this._tests.Passed, this._tests.Failed), Is.EqualTo((total, passed, failed)));
    var diagnostic = PhpRunner.Explain(this._tests).Single();
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo((code, $"phpunit: {message}")));
  }

  /// <summary>Composer refuses every download with COMPOSER_DISABLE_NETWORK, so an install that succeeded under it used the cache alone.</summary>
  [Then("^no network connection was attempted during composer install$")]
  public void Offline() {
    var install = this._recorder.Plans.SelectMany(plan => plan.Build).Single(step => step.Toolchain == PhpRunner.ComposerToolchain);
    Assert.That(install.Environment["COMPOSER_DISABLE_NETWORK"], Is.EqualTo("1"));
    Assert.That(this._tests, Is.Not.Null);
  }

}
