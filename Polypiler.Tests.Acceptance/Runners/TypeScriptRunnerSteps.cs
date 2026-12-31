using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Verification.Running.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>The steps of <c>tests/features/infra/infra-run-ts.feature</c>, on the fixtures of <c>tests/fixtures/runner-typescript</c>.</summary>
[Binding, Scope(Feature = "TypeScript toolchain runner")]
public sealed class TypeScriptRunnerSteps : IDisposable {

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-typescript-steps-");
  private RunnerInput? _input;
  private VectorFile? _vectors;
  private RunLimits? _limits;
  private ComparisonReport? _report;
  private CompileResult? _compiled;
  private IReadOnlyList<CallOutcome>? _outcomes;
  private IReadOnlyList<Diagnostic>? _failure;

  public void Dispose() => this._workspace.Delete(true);

  private TypeScriptRunner Runner => TypeScriptRunnerCaseTests.Runner(this._workspace.FullName, this._limits);

  private static string Fixture(string file) => File.ReadAllText(Path.Combine(TypeScriptRunnerCaseTests.Fixtures, file));

  [Given("^the fixture " + StepText.Quoted + " exporting " + StepText.Quoted + " with the supplied signature " + StepText.Quoted + "$")]
  public void FixtureWithSignature(string file, string declaration, string signature) {
    Assert.That(Fixture(file), Does.Contain("export function " + declaration));
    this._input = TypeScriptRunnerCaseTests.FixtureInput(file, declaration[..declaration.IndexOf('(')], signature);
  }

  [Given("^the vector file " + StepText.Quoted + " with the inputs " + StepText.Quoted + ", " + StepText.Quoted + " and " + StepText.Quoted + " as bytes images$")]
  public void VectorFileOf(string file, string first, string second, string third) {
    this._vectors = VectorFile.Load(Path.Combine(TypeScriptRunnerCaseTests.Fixtures, file));
    var images = new[] { first, second, third }.Select(text => Convert.ToHexStringLower([.. BitConverter.GetBytes(text.Length), .. Encoding.ASCII.GetBytes(text)]));
    Assert.That(this._vectors.Vectors.Select(vector => Convert.ToHexStringLower(vector.Input)), Is.EqualTo(images));
  }

  [When("^RunVectors compiles it with typescript and executes it on node$")]
  [When("^RunVectors runs$")]
  public void RunVectors() => this._report = this.Runner.RunVectors(this._input!, this._vectors!);

  [Then(@"^the comparison report lists (\d+) vectors, (\d+) equal, (\d+) mismatches$")]
  public void Counts(int total, int equal, int mismatches)
    => Assert.That((this._report!.Total, this._report.Passed, this._report.Outcomes.Count(outcome => !outcome.Passed)), Is.EqualTo((total, equal, mismatches)));

  [Then(@"^the actual output images are (\w+), (\w+) and (\w+)$")]
  public void ActualImages(string first, string second, string third)
    => Assert.That(this._report!.Outcomes.Select(outcome => outcome.ActualHex), Is.EqualTo(new[] { first, second, third }));

  [Given("^the compiled module of " + StepText.Quoted + " with the (derived|supplied) signature " + StepText.Quoted + "$")]
  public void CompiledModule(string source, string origin, string signature) {
    var export = source[(source.IndexOf("function ", StringComparison.Ordinal) + 9)..source.IndexOf('(')];
    var files = TypeScriptRunnerCaseTests.Files(export + ".ts", source);
    var supplied = NodeRunnerCaseTests.Signature(signature);
    if (origin == "derived")
      Assert.That(this.Runner.Derive(files, export).ToString(), Is.EqualTo(supplied.ToString()));

    this._input = new(files, export, supplied, "typescript", TrustLevel.Trusted);
    this._compiled = this.Runner.Compile(this._input);
    Assert.That(this._compiled.Outcome, Is.EqualTo(RunOutcome.Completed));
  }

  [When(@"^ExecuteFunction runs " + StepText.Quoted + @" on the tuples \((.+)\), \((.+)\) and \((.+)\)$")]
  public void RunTuples(string export, string first, string second, string third)
    => this.Execute(export, [.. new[] { first, second, third }.Select(tuple => Convert.ToHexStringLower([.. tuple.Split(',').SelectMany(value => BitConverter.GetBytes(double.Parse(value, CultureInfo.InvariantCulture)))]))]);

  [When(@"^ExecuteFunction runs " + StepText.Quoted + @" on the image (\w+)$")]
  public void RunImage(string export, string image) => this.Execute(export, image);

  [When(@"^ExecuteFunction runs " + StepText.Quoted + @" on the images (\w+) and (\w+)$")]
  public void RunImages(string export, string first, string second) => this.Execute(export, first, second);

  private void Execute(string export, params string[] images)
    => this._outcomes = this.Runner.ExecuteFunction(this._compiled!.Directory, export, this._input!.Signature, [.. images.Select(Convert.FromHexString)]);

  [Then(@"^it returns (\d+) outcomes in call order$")]
  public void OutcomeCount(int count) => Assert.That(this._outcomes, Has.Count.EqualTo(count));

  [Then(@"^the output images are (\w+), (\w+) and (\w+)$")]
  public void OutputImages(string first, string second, string third)
    => Assert.That(this._outcomes!.Select(NodeRunnerCaseTests.Outcome), Is.EqualTo(new[] { first, second, third }));

  [Then(@"^the image is (\w+)$")]
  public void OnlyImage(string image) => Assert.That(this._outcomes!.Select(NodeRunnerCaseTests.Outcome), Is.EqualTo(new[] { image }));

  [Then(@"^outcome (\d+) is the image (\w+)$")]
  public void OutcomeImage(int index, string image) => Assert.That(NodeRunnerCaseTests.Outcome(this._outcomes![index]), Is.EqualTo(image));

  [Then(@"^outcome (\d+) is the trap line " + StepText.Quoted + "$")]
  public void OutcomeTrap(int index, string line) => Assert.That(NodeRunnerCaseTests.Outcome(this._outcomes![index]), Is.EqualTo(line));

  [Given("^the fixture " + StepText.Quoted + " and the vector file " + StepText.Quoted + " expecting (\\w+) for " + StepText.Quoted + "$")]
  public void MismatchFixture(string file, string vectors, string expected, string name) {
    this._vectors = VectorFile.Load(Path.Combine(TypeScriptRunnerCaseTests.Fixtures, vectors));
    Assert.That(this._vectors.Vectors.Single(vector => vector.Name == name).Expected, Is.EqualTo(Convert.FromHexString(expected)));
    this._input = TypeScriptRunnerCaseTests.FixtureInput(file, this._vectors.Export!, "(data: bytes in) -> u32");
  }

  [Then(@"^it fails with (PLY\d{4}) and the case detail (PLY\d{4}) naming expected (\d+) and actual (\d+)$")]
  public void Mismatch(string comparer, string detail, string expected, string actual) {
    var diagnostics = TypeScriptRunner.Explain(this._report!, this._vectors!);

    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { comparer, detail }));
    Assert.That(diagnostics[1].Message, Is.EqualTo($"call 0: expected {expected}, actual {actual}"));
  }

  [Then("^the report does not say " + StepText.Quoted + "$")]
  public void NotPassed(string word) {
    Assert.That(this._report!.Verified, Is.False);
    Assert.That(this._report.Outcomes.Any(outcome => outcome.Passed), Is.False, word);
  }

  [Given("^the fixture " + StepText.Quoted + " containing " + StepText.Quoted + "$")]
  public void FixtureContaining(string file, string text) {
    Assert.That(Fixture(file), Does.Contain(text));
    this._input = TypeScriptRunnerCaseTests.FixtureInput(file, "x", "() -> f64");
  }

  [When("^Compile runs$")]
  public void Compile() => this._compiled = this.Runner.Compile(this._input!);

  [Then(@"^it fails with (PLY\d{4}) and (PLY\d{4}) carrying " + StepText.Quoted + @" at line (\d+)$")]
  public void Rejected(string build, string rejection, string id, int line) {
    Assert.That(this._compiled!.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(this._compiled.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { build, rejection }));
    Assert.That((this._compiled.Diagnostics[1].Message.Contains(id, StringComparison.Ordinal), this._compiled.Diagnostics[1].Line), Is.EqualTo((true, line)));
  }

  [Then("^node is not started$")]
  public void NodeNotStarted() {
    Assert.That(this._compiled!.Build.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That((this._compiled.Build.Stdout.Length, this._compiled.Build.ExitCode), Is.EqualTo((0, -1)));
  }

  [Given("^the fixture " + StepText.Quoted + " exporting " + StepText.Quoted + " with the body " + StepText.Quoted + "$")]
  public void EndlessFixture(string file, string export, string body) {
    Assert.That(Fixture(file), Does.Contain(body));
    this._limits = RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(3));
    this._input = TypeScriptRunnerCaseTests.FixtureInput(file, export, "() -> void");
    this._compiled = this.Runner.Compile(this._input);
    // A build that failed leaves no directory, and the call would report that as PLY1995 (#2878).
    Assert.That(this._compiled.Outcome, Is.EqualTo(RunOutcome.Completed), () => string.Join("\n", this._compiled.Diagnostics.Select(diagnostic => $"{diagnostic}: {diagnostic.Cause}")));
  }

  [When(@"^ExecuteFunction runs " + StepText.Quoted + " on the empty tuple$")]
  public void RunEmpty(string export) {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Execute(export, ""));
    this._failure = error!.Diagnostics;
  }

  [Then(@"^it fails with the time-limit diagnostic (PLY\d{4}) of the sandbox$")]
  public void TimedOut(string code) => Assert.That(this._failure!.Select(diagnostic => diagnostic.Code), Does.Contain(code));

  [Then("^no result is marked verified$")]
  public void NothingVerified() => Assert.That(this._outcomes, Is.Null);

}
