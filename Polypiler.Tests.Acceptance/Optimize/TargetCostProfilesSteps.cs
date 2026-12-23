using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Support;
using Polypiler.Tooling;
using Polypiler.Tooling.Cost;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/opt-target-cost-profiles.feature</c> (#2201): the cost profiles the
/// repository ships for its prototype targets, the key that cites their benchmark, and <c>cost derive</c>.
/// </summary>
[Binding, Scope(Feature = "Cost profiles of the prototype targets")]
public sealed class TargetCostProfilesSteps {

  private static readonly OperationKey _rotate = OperationKey.Parse("RotateLeft.u32");

  private string? _path;
  private string? _text;
  private TargetCostProfile? _profile;
  private Diagnostic? _error;
  private string? _report;
  private string? _derived;

  [Given(@"^the file (spec/targets/[a-z]+/[a-z0-9.]+/cost\.yaml)$")]
  public void ShippedFile(string path) {
    this._path = path;
    this._text = DocumentationChecks.ReadLf(path);
  }

  [Given("^a copy of the (\\w+) cost\\.yaml without the key " + StepText.Quoted + "$")]
  public void CopyWithoutKey(string profile, string key) {
    this._path = $"spec/targets/javascript/{profile}/cost.yaml";
    var lines = DocumentationChecks.ReadLf(this._path).Split('\n').ToList();
    var start = lines.FindIndex(line => line.StartsWith(key + ":", StringComparison.Ordinal));
    Assert.That(start, Is.Not.Negative, $"the file has no key {key}");
    var end = lines.FindIndex(start + 1, line => line.Length > 0 && !line.StartsWith(' '));
    lines.RemoveRange(start, end - start);
    this._text = string.Join('\n', lines);
  }

  [When("^TargetCostProfile loads it$")]
  [When("^the cost-profile check runs$")]
  public void Load() {
    try {
      this._profile = TargetCostProfile.Parse(this._text!, this._path!);
    } catch (CostProfileException exception) {
      this._error = exception.Diagnostic;
    }
  }

  [Then("^no PLY0356 is reported$")]
  public void NoError() => Assert.That(this._error, Is.Null, this._error?.ToString());

  [Then("^the profile prices exactly the forms ([a-z, ]+) for RotateLeft of u32$")]
  public void PricesForms(string forms) {
    var rotate = this._profile!.Operations[_rotate];
    var listed = new[] { ("native", rotate.Native is not null), ("sequence", rotate.Sequence is not null), ("helper", rotate.Helper is not null) }
      .Where(form => form.Item2).Select(form => form.Item1);
    Assert.That(listed, Is.EqualTo(forms.Split(", ")));
  }

  [Then("^its source is measured and names a report that exists$")]
  public void SourceIsMeasured() {
    var source = this._profile!.Source;
    Assert.That((source.Kind, source.Issue), Is.EqualTo((CostSourceKind.Measured, (string?)null)));
    Assert.That(File.Exists(Path.Combine(DocumentationChecks.Root, source.Report!)), source.Report);
    Assert.That(source.Run, Does.Match(@"^https://github\.com/Hawkynt/Polypiler/actions/runs/\d+$"));
  }

  [Then("^it reports (PLY\\d{4}) naming the key path " + StepText.Quoted + "$")]
  public void ReportsKeyPath(string code, string key) {
    Assert.That(this._error, Is.Not.Null);
    Assert.That((this._error!.Code, this._error.Message), Is.EqualTo((code, $"cost profile '{this._path}': {key}: required")));
  }

  [Given(@"^the report fixture (tests/fixtures/optimize/cost/report-sample\.json) with Add\.u32 at ([\d.]+) ns, the empty loop at ([\d.]+) ns and RotateLeft\.u32 sequence at ([\d.]+) ns$")]
  public void ReportFixture(string path, double add, double loop, double rotate) {
    this._report = path;
    using var document = JsonDocument.Parse(DocumentationChecks.ReadLf(path));
    var launch = document.RootElement.GetProperty("launches")[0];
    Assert.That((launch.GetProperty("forms").GetProperty("Add.u32").GetProperty("native").GetDouble(), launch.GetProperty("loop").GetDouble(),
      launch.GetProperty("forms").GetProperty("RotateLeft.u32").GetProperty("sequence").GetDouble()), Is.EqualTo((add, loop, rotate)));
  }

  [When("^polypiler-tooling cost derive runs on it$")]
  public void Derive() {
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-cost-" + Guid.NewGuid().ToString("N"));
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      var exitCode = new CostCommand(DocumentationChecks.Root).Run(["derive", "--report", this._report!, "--profile", "fixture/sample", "--out", Path.Combine(folder, "cost.yaml")], output, error);
      Assert.That(exitCode, Is.EqualTo(Program.Success), error.ToString());
      this._derived = File.ReadAllText(Path.Combine(folder, "cost.yaml"));
    } finally {
      if (Directory.Exists(folder))
        Directory.Delete(folder, true);
    }
  }

  [Then(@"^RotateLeft\.u32 sequence has latency (\d+)$")]
  public void SequenceLatency(long latency)
    => Assert.That(TargetCostProfile.Parse(this._derived!, "cost.yaml").Operations[_rotate].Sequence?.Latency, Is.EqualTo(latency));

}
