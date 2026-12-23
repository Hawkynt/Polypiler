using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tests.Tooling.Ci;

/// <summary>
/// The push tier in the repository's workflows (CONTRIBUTING.md, "The three tiers"): ci.yml runs every job
/// when its inputs are absent - the merge train's dispatch and release.yml - and only the selected
/// layers, core-focus and the structural jobs with <c>tier: push</c>; smoke.yml calls it with the
/// selection inside its own run.
/// </summary>
[TestFixture]
public sealed class PushTierWorkflowTests {

  private const string LayerGuard = "${{{{ inputs.layers == '' || contains(fromJSON(inputs.layers || '[]'), '{0}') }}}}";

  private const string FullOnly = "inputs.tier != 'push'";

  /// <summary>The jobs the push tier runs whatever changed: cheap, and they break trains.</summary>
  private static readonly string[] _structural = ["generated-docs", "licence-fence", "golden-integrity"];

  private static WorkflowFile Ci => WorkflowFile.Load(Path.Combine(PrototypeFixture.RepositoryRoot, WorkflowFile.RepositoryPath), WorkflowFile.RepositoryPath);

  private static JsonObject Yaml(string relative) => (JsonObject)YamlToJson.Read(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, relative)), out _)!;

  /// <summary>Test design 8: each layer job runs when <c>layers</c> is empty or names it.</summary>
  [Test]
  public void EveryLayerJob_IsGuardedByTheLayersInput() {
    var workflow = Ci;
    foreach (var layer in CiLayer.LoadAll(PrototypeFixture.RepositoryRoot).Layers) {
      var condition = workflow.Job(layer.Job)!.Condition;
      var guard = string.Format(System.Globalization.CultureInfo.InvariantCulture, LayerGuard, layer.Name)[4..^3];
      if (layer.Push == CiPush.Focus)
        Assert.That(condition, Is.EqualTo($"${{{{ {FullOnly} && ({guard}) }}}}"), layer.Job);
      else
        Assert.That(condition, Is.EqualTo(string.Format(System.Globalization.CultureInfo.InvariantCulture, LayerGuard, layer.Name)), layer.Job);
    }
  }

  /// <summary>
  /// Test design 8: with the defaults every job but core-focus runs - a job has no condition, the layers
  /// guard, or a condition that holds for <c>tier: full</c> - and nothing outside the layer jobs, the
  /// structural ones and core-focus runs in the push tier.
  /// </summary>
  [Test]
  public void EveryOtherJob_RunsInTheFullTier_AndTheStructuralOnesInThePushTierToo() {
    var layerJobs = CiLayer.LoadAll(PrototypeFixture.RepositoryRoot).Layers.Select(layer => layer.Job).ToHashSet();
    foreach (var job in Ci.Jobs.Where(job => !layerJobs.Contains(job.Id))) {
      if (_structural.Contains(job.Id))
        Assert.That(job.Condition, Is.Null, job.Id);
      else if (job.Id == "core-focus")
        Assert.That(job.Condition, Is.EqualTo("${{ inputs.tier == 'push' && contains(fromJSON(inputs.layers || '[]'), 'core') }}"));
      else if (job.Id == "python-interop-windows")
        Assert.That(job.Condition, Is.EqualTo(string.Format(System.Globalization.CultureInfo.InvariantCulture, LayerGuard, "pyperl")));
      else if (job.Id == "wake-train")
        Assert.That(job.Condition, Is.EqualTo("${{ always() && github.ref_name == 'merge-train' }}"));
      else
        Assert.That(job.Condition, Does.Contain(FullOnly), job.Id);
    }
  }

  [Test]
  public void CiInputs_DefaultToTheFullBattery_OnBothTriggers() {
    var on = Yaml(WorkflowFile.RepositoryPath)["on"]!;
    foreach (var trigger in new[] { "workflow_call", "workflow_dispatch" }) {
      var inputs = on[trigger]!["inputs"]!;
      Assert.That((inputs["tier"]!["default"]!.GetValue<string>(), inputs["tier"]!["required"]!.GetValue<bool>()), Is.EqualTo(("full", false)), trigger);
      Assert.That((inputs["layers"]!["default"]!.GetValue<string>(), inputs["layers"]!["required"]!.GetValue<bool>()), Is.EqualTo(("", false)), trigger);
    }
  }

  /// <summary>Smoke calls ci.yml with the selection, so that a push-tier failure fails Smoke, the check the train boards on.</summary>
  [Test]
  public void Smoke_CallsCiWithThePushTierSelection_AndWakesTheTrainAfterIt() {
    var jobs = Yaml(".github/workflows/smoke.yml")["jobs"]!;
    var push = jobs["push-tier"]!;
    Assert.That(push["uses"]!.GetValue<string>(), Is.EqualTo("./.github/workflows/ci.yml"));
    Assert.That(push["with"]!["tier"]!.GetValue<string>(), Is.EqualTo("push"));
    Assert.That(push["with"]!["layers"]!.GetValue<string>(), Is.EqualTo("${{ needs.push-tier-select.outputs.layers }}"));
    Assert.That(jobs["push-tier-select"]!["steps"]!.AsArray().Select(step => step!["run"]?.GetValue<string>() ?? "").Any(run => run.Contains("ci matrix --changed \"$RUNNER_TEMP/changed.txt\" --tier push", System.StringComparison.Ordinal)), Is.True);
    Assert.That(jobs["wake-train"]!["needs"]!.AsArray().Select(need => need!.GetValue<string>()), Is.EqualTo(new[] { "smoke", "push-tier" }));
  }

}
