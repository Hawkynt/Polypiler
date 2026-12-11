using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

/// <summary>The steps of <c>tests/features/infra/infra-run-rb.feature</c>, on the fixtures of <c>tests/fixtures/runner-ruby</c>.</summary>
[Binding, Scope(Feature = "Ruby toolchain runner")]
public sealed class RubyRunnerSteps : IDisposable {

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-ruby-steps-");
  private string _source = "";
  private string _signature = "";
  private RunLimits? _limits;
  private VectorFile? _vectors;
  private ComparisonReport? _report;
  private CompileResult? _compiled;
  private IReadOnlyList<string>? _lines;
  private IReadOnlyList<CallOutcome>? _outcomes;
  private IReadOnlyList<Diagnostic>? _failure;

  public void Dispose() => this._workspace.Delete(true);

  private RubyRunner Runner {
    get {
      new RequiresToolchainAttribute(RubyRunner.Toolchain).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));
      return RubyRunnerCaseTests.Runner(this._workspace.FullName, this._limits);
    }
  }

  private RunnerInput Input(string export, string signature) => RubyRunnerCaseTests.Input("fixture.rb", this._source, export, signature);

  private static string Image(params string[] values) => string.Concat(values.Select(value => Convert.ToHexStringLower(BitConverter.GetBytes(int.Parse(value.Trim(), System.Globalization.CultureInfo.InvariantCulture)))));

  [Given("^the Ruby file " + StepText.Quoted + "$")]
  public void RubyFile(string source) => this._source = source + "\n";

  [Given(@"^a vector file for the export " + StepText.Quoted + " with the signature " + StepText.Quoted + @" and the vectors \((-?\d+), (-?\d+)\) -> (-?\d+) and \((-?\d+), (-?\d+)\) -> (-?\d+)$")]
  public void Vectors(string export, string signature, string a1, string b1, string r1, string a2, string b2, string r2) {
    this._signature = signature;
    string Vector(string a, string b, string r) => "{\"name\":\"(" + a + ", " + b + ")\",\"input\":{\"hex\":\"" + Image(a, b) + "\"},\"expected\":{\"hex\":\"" + Image(r) + "\"}}";
    this._vectors = VectorFile.Parse("{\"schema\":1, \"fixture\":\"runner-ruby/steps\", "
      + "\"provenance\":{\"kind\":\"published\",\"source\":\"Ruby core reference, Integer#+\",\"detail\":\"by hand\",\"generatedBy\":\"hand\"}, "
      + "\"export\":" + System.Text.Json.JsonSerializer.Serialize(export) + ", "
      + "\"signature\":{\"parameters\":[{\"name\":\"a\",\"type\":\"i32\"},{\"name\":\"b\",\"type\":\"i32\"}],\"result\":\"i32\"}, "
      + "\"vectors\":[" + Vector(a1, b1, r1) + "," + Vector(a2, b2, r2) + "]}", "steps.vectors.json");
    Assert.That(this._vectors.Signature!.Parameters, Is.EqualTo(NodeRunnerCaseTests.Signature(signature).Parameters));
  }

  [When("^RunVectors is executed with the profile (ruby/3.4)$")]
  public void RunVectorsWith(string profile) {
    Assert.That(profile, Is.EqualTo("ruby/3.4"));
    this._report = this.Runner.RunVectors(this.Input(this._vectors!.Export!, this._signature), this._vectors);
  }

  [Then(@"^the report lists (\d+) vectors passed and (\d+) failed$")]
  public void Counts(int passed, int failed)
    => Assert.That((this._report!.Passed, this._report.Outcomes.Count(outcome => !outcome.Passed)), Is.EqualTo((passed, failed)));

  [Then(@"^the report lists (\d+) vectors passed$")]
  public void Passed(int passed) => Assert.That(this._report!.Passed, Is.EqualTo(passed));

  [Then("^the first vector has the input image " + StepText.Quoted + " and the output image " + StepText.Quoted + "$")]
  public void FirstVector(string input, string output)
    => Assert.That((Convert.ToHexStringLower(this._vectors!.Vectors[0].Input), this._report!.Outcomes[0].ActualHex), Is.EqualTo((input, output)));

  [Given("^the fixture " + StepText.Quoted + " and the signature " + StepText.Quoted + "$")]
  public void Fixture(string source, string signature) {
    this._source = source + "\n";
    this._signature = signature;
  }

  private void Execute(string export, params string[] images) {
    var runner = this.Runner;
    var input = this.Input(export, this._signature);
    var built = runner.Compile(input);
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", built.Diagnostics));
    this._outcomes = runner.ExecuteFunction(built.Directory, export, input.Signature, [.. images.Select(Convert.FromHexString)]);
    this._lines = [.. this._outcomes.Select(NodeRunnerCaseTests.Outcome)];
  }

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + @" with the input images of \((.+?)\), \((.+?)\) and \((.+?)\)$")]
  public void ThreeImages(string export, string first, string second, string third)
    => this.Execute(export, [.. new[] { first, second, third }.Select(tuple => Image(tuple.Split(',')))]);

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + @" with the input image of \((-?\d+)\)$")]
  public void OneImage(string export, string value) {
    if (this._limits is null) {
      this.Execute(export, Image(value));
      return;
    }

    this._signature = "(n: i32 in) -> i32";
    this._failure = Assert.Throws<LanguageRunnerException>(() => this.Execute(export, Image(value)))!.Diagnostics;
  }

  [Then("^the driver prints exactly the lines " + StepText.Quoted + ", " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void Lines(string first, string second, string third) => Assert.That(this._lines, Is.EqualTo(new[] { first, second, third }));

  [Then("^ExecuteFunction returns three CallOutcomes in that order, the second with the trap class (.+)$")]
  public void ThreeOutcomes(string trap) {
    Assert.That(this._outcomes, Has.Count.EqualTo(3));
    Assert.That((this._outcomes![0].Trap, this._outcomes[1].Trap, this._outcomes[2].Trap), Is.EqualTo(((TrapClass?)null, TrapClass.Parse(trap), (TrapClass?)null)));
  }

  [Then("^the driver prints the line " + StepText.Quoted + "$")]
  public void Line(string line) => Assert.That(this._lines, Is.EqualTo(new[] { line }));

  [Given("^the fixture add.rb and the vector file mismatch.vectors.json expecting add\\(2, 3\\) = 6$")]
  public void MismatchFixture() {
    this._source = File.ReadAllText(Path.Combine(RubyRunnerCaseTests.Fixtures, "add.rb"));
    this._signature = "(a: i32 in, b: i32 in) -> i32";
    this._vectors = VectorFile.Load(Path.Combine(RubyRunnerCaseTests.Fixtures, "mismatch.vectors.json"));
  }

  [When("^RunVectors is executed$")]
  public void RunVectors() => this._report = this.Runner.RunVectors(this.Input(this._vectors!.Export!, this._signature), this._vectors);

  [Then(@"^the operation fails with the diagnostics (PLY\d{4}) and (PLY\d{4}) " + StepText.Quoted + "$")]
  public void Mismatch(string comparer, string detail, string message) {
    var diagnostics = RubyRunner.Explain(this._report!, this._vectors!);
    Assert.That(this._report!.Verified, Is.False);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { comparer, detail }));
    Assert.That(diagnostics[1].Message, Is.EqualTo(message));
  }

  [When("^Compile is executed$")]
  public void Compile() => this._compiled = this.Runner.Compile(this.Input("f", "() -> i32"));

  [Then(@"^the operation fails with the diagnostics (PLY\d{4}) and (PLY\d{4})$")]
  public void Rejected(string build, string rejection) {
    Assert.That(this._compiled!.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(this._compiled.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { build, rejection }));
  }

  [Then("^no driver is started$")]
  public void NoDriver() => Assert.That(Directory.Exists(this._compiled!.Directory), Is.False);

  [Given(@"^the fixture spin.rb and a wall-time limit of (\d+) seconds$")]
  public void Spin(int seconds) {
    this._source = File.ReadAllText(Path.Combine(RubyRunnerCaseTests.Fixtures, "spin.rb"));
    this._limits = RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(seconds));
  }

  [Then(@"^the operation fails with diagnostic (PLY\d{4})$")]
  public void FailsWith(string code) => Assert.That(this._failure!.Select(diagnostic => diagnostic.Code), Does.Contain(code));

  [Then("^no outcome is returned for any call$")]
  public void NoOutcome() => Assert.That(this._outcomes, Is.Null);

}
