using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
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

/// <summary>The steps of <c>tests/features/infra/infra-run-pl.feature</c>, on the fixtures of <c>tests/fixtures/runner-perl</c>.</summary>
[Binding, Scope(Feature = "Perl toolchain runner")]
public sealed partial class PerlRunnerSteps : IDisposable {

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-perl-steps-");
  private string _name = "";
  private string _source = "";
  private string _signature = "";
  private RunLimits? _limits;
  private VectorFile? _vectors;
  private ComparisonReport? _report;
  private CompileResult? _compiled;
  private IReadOnlyList<string>? _lines;
  private readonly List<string> _contextLines = [];
  private IReadOnlyList<Diagnostic>? _failure;

  public void Dispose() => this._workspace.Delete(true);

  private PerlRunner Runner => PerlRunnerCaseTests.Runner(this._workspace.FullName, this._limits);

  private RunnerInput Input(string export, string signature, string profile = "perl/5")
    => PerlRunnerCaseTests.Input(this._name, this._source, export, signature, profile);

  private void Module(string source) {
    this._source = source;
    this._name = PackageName().Match(source).Groups["name"].Value + ".pm";
  }

  private static string Image(params string[] values) => string.Concat(values.Select(value => {
    var number = BigInteger.Parse(value.Trim(), CultureInfo.InvariantCulture);
    return Convert.ToHexStringLower(BitConverter.GetBytes(number < 0 ? (ulong)(long)number : (ulong)number));
  }));

  [Given("^the Perl module " + StepText.Quoted + " with the signature " + StepText.Quoted + " in scalar context$")]
  public void ModuleWithSignature(string source, string signature) {
    this.Module(source);
    this._signature = signature;
  }

  [Given(@"^a vector file with the vectors add\((-?\d+), (-?\d+)\) = (-?\d+) and add\((-?\d+), (-?\d+)\) = (-?\d+)$")]
  public void Vectors(string a1, string b1, string r1, string a2, string b2, string r2) {
    var signature = NodeRunnerCaseTests.Signature(this._signature);
    string Vector(string a, string b, string r) => "{\"name\":\"add(" + a + ", " + b + ")\",\"input\":{\"hex\":\"" + Image(a, b) + "\"},\"expected\":{\"hex\":\"" + Image(r) + "\"}}";
    this._vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"runner-perl/steps", "provenance":{"kind":"published","source":"perlop","detail":"by hand","generatedBy":"hand"},
       "export":"Add::add", "signature":{"parameters":[{"name":"a","type":"i64"},{"name":"b","type":"i64"}],"result":"i64"},
       "vectors":[
      """ + Vector(a1, b1, r1) + "," + Vector(a2, b2, r2) + "]}", "steps.vectors.json");
    Assert.That(this._vectors.Signature!.Parameters, Is.EqualTo(signature.Parameters));
  }

  [When("^RunVectors is executed with the profile (perl/5)$")]
  public void RunVectorsWith(string profile) => this._report = this.Runner.RunVectors(this.Input(this._vectors!.Export!, this._signature, profile), this._vectors);

  [Then(@"^the report lists (\d+) vectors passed and (\d+) failed$")]
  public void Counts(int passed, int failed)
    => Assert.That((this._report!.Passed, this._report.Outcomes.Count(outcome => !outcome.Passed)), Is.EqualTo((passed, failed)));

  [Then("^the vector " + StepText.Quoted + " has the input image " + StepText.Quoted + " and the output image " + StepText.Quoted + "$")]
  public void VectorImages(string name, string input, string output) {
    var index = this._vectors!.Vectors.ToList().FindIndex(vector => vector.Name == name);
    Assert.That((Convert.ToHexStringLower(this._vectors.Vectors[index].Input), this._report!.Outcomes[index].ActualHex), Is.EqualTo((input, output)));
  }

  [Given("^the fixture " + StepText.Quoted + " with the signature " + StepText.Quoted + "$")]
  public void FixtureSource(string source, string signature) {
    this.Module(source);
    this._signature = signature;
  }

  [Given("^the fixture (\\w+\\.pm) with the signature " + StepText.Quoted + "$")]
  public void FixtureFile(string file, string signature) {
    this.Module(File.ReadAllText(Path.Combine(PerlRunnerCaseTests.Fixtures, file)));
    this._signature = signature;
  }

  private IReadOnlyList<string> Execute(string export, string signature, string profile, params string[] images) {
    var input = this.Input(export, signature, profile);
    var built = this.Runner.Compile(input);
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed));
    return [.. this.Runner.ExecuteFunction(built.Directory, export, input.Signature, [.. images.Select(Convert.FromHexString)]).Select(NodeRunnerCaseTests.Outcome)];
  }

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + @" with the tuples \((.+?)\), \((.+?)\) and \((.+?)\)$")]
  public void ThreeTuples(string export, string first, string second, string third)
    => this._lines = this.Execute(export, this._signature, "perl/5", [.. new[] { first, second, third }.Select(tuple => Image(tuple.Split(',')))]);

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + @" with the tuples \(([^()]+)\) and \(([^()]+)\)$")]
  public void TwoTuples(string export, string first, string second)
    => this._lines = this.Execute(export, this._signature, "perl/5", [.. new[] { first, second }.Select(tuple => Image(tuple.Split(',')))]);

  [Then("^the driver prints exactly the lines " + StepText.Quoted + ", " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void Lines(string first, string second, string third) => Assert.That(this._lines, Is.EqualTo(new[] { first, second, third }));

  [Then("^ExecuteFunction returns three results in that order$")]
  public void ThreeResults() => Assert.That(this._lines, Has.Count.EqualTo(3));

  [Then("^the first line is " + StepText.Quoted + "$")]
  public void FirstLine(string line) => Assert.That(this._lines![0], Is.EqualTo(line));

  [Then("^the second line starts with " + StepText.Quoted + "$")]
  public void SecondLine(string prefix) => Assert.That(this._lines![1], Does.StartWith(prefix));

  [When("^ExecuteFunction is called for " + StepText.Quoted + " once with the signature " + StepText.Quoted + " in scalar context and once with " + StepText.Quoted + " in list context$")]
  public void BothContexts(string export, string scalar, string list) {
    this._contextLines.Add(this.Execute(export, scalar, "perl/5;context=scalar", "").Single());
    this._contextLines.Add(this.Execute(export, list, "perl/5;context=list", "").Single());
  }

  [Then("^the scalar-context line is " + StepText.Quoted + "$")]
  public void ScalarLine(string line) => Assert.That(this._contextLines[0], Is.EqualTo(line));

  [Then("^the list-context line is " + StepText.Quoted + "$")]
  public void ListLine(string line) => Assert.That(this._contextLines[1], Is.EqualTo(line));

  [Given("^the fixture Add.pm and a vector file expecting add\\(2, 3\\) = 6$")]
  public void MismatchFixture() {
    this.Module(File.ReadAllText(Path.Combine(PerlRunnerCaseTests.Fixtures, "Add.pm")));
    this._signature = "(a: i64 in, b: i64 in) -> i64";
    this._vectors = VectorFile.Load(Path.Combine(PerlRunnerCaseTests.Fixtures, "Mismatch.vectors.json"));
  }

  [When("^RunVectors is executed$")]
  public void RunVectors() => this._report = this.Runner.RunVectors(this.Input(this._vectors!.Export!, this._signature), this._vectors);

  [Then(@"^the operation fails with the diagnostics (PLY\d{4}) and (PLY\d{4}) " + StepText.Quoted + "$")]
  public void Mismatch(string comparer, string detail, string message) {
    var diagnostics = PerlRunner.Explain(this._report!, this._vectors!);
    Assert.That(this._report!.Verified, Is.False);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { comparer, detail }));
    Assert.That(diagnostics[1].Message, Is.EqualTo(message));
  }

  [Given("^the Perl module " + StepText.Quoted + "$")]
  public void ModuleOnly(string source) => this.Module(source);

  [When("^Compile is executed$")]
  public void Compile() => this._compiled = this.Runner.Compile(this.Input("Broken::f", "() -> i64"));

  [Then(@"^the operation fails with the diagnostics (PLY\d{4}) and (PLY\d{4}) carrying " + StepText.Quoted + "$")]
  public void Rejected(string build, string rejection, string text) {
    Assert.That(this._compiled!.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(this._compiled.Diagnostics.Select(diagnostic => diagnostic.Code).Distinct(), Is.EqualTo(new[] { build, rejection }));
    Assert.That(this._compiled.Diagnostics.Where(diagnostic => diagnostic.Code == rejection).Select(diagnostic => diagnostic.Message), Has.Some.Contains(text));
  }

  [Given("^the fixture " + StepText.Quoted + @" and a wall-time limit of (\d+) seconds$")]
  public void EndlessFixture(string source, int seconds) {
    this.Module(source);
    this._limits = RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(seconds));
  }

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + " with one empty tuple$")]
  public void EmptyTuple(string export)
    => this._failure = Assert.Throws<LanguageRunnerException>(() => this.Execute(export, "() -> void", "perl/5", ""))!.Diagnostics;

  [Then(@"^the operation fails with diagnostic (PLY\d{4})$")]
  public void FailsWith(string code) => Assert.That(this._failure!.Select(diagnostic => diagnostic.Code), Does.Contain(code));

  [Then("^no result is returned for any tuple$")]
  public void NoResult() => Assert.That(this._lines, Is.Null);

  [GeneratedRegex(@"package\s+(?<name>[\w:]+)\s*;")]
  private static partial Regex PackageName();

}
