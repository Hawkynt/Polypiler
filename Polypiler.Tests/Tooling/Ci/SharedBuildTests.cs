using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tests.Tooling.Ci;

/// <summary>
/// The Release build the jobs of <c>.github/workflows/ci.yml</c> share (CONTRIBUTING.md, "One build per
/// operating system"): one job makes it, every job that tests it unpacks it, and none builds it again.
/// </summary>
[TestFixture]
public sealed class SharedBuildTests {

  private const string BuildJob = "shared-build";

  private const string Action = "./.github/actions/shared-build";

  /// <summary>The jobs that build in Release for themselves: other paths than the shared build's, the tooling alone, or the build is what they check.</summary>
  private static readonly string[] _ownBuild = [BuildJob, "layer-native", "generated-docs", "licence-fence", "coverage-gate", "golden-integrity", "bitperm-drift", "rebuild-check", "parser-bench"];

  private static JsonObject Yaml(params string[] path) => (JsonObject)YamlToJson.Read(File.ReadAllText(Path.Combine([PrototypeFixture.RepositoryRoot, .. path])), out _)!;

  private static readonly JsonObject _jobs = (JsonObject)Yaml(".github", "workflows", "ci.yml")["jobs"]!;

  private static JsonObject[] Steps(JsonNode job) => [.. (job["steps"] as JsonArray ?? []).OfType<JsonObject>()];

  private static string Run(JsonObject step) => (string?)step["run"] ?? "";

  private static string[] Needs(JsonNode job) => job["needs"] switch {
    JsonArray several => [.. several.Select(need => (string)need!)],
    { } one => [(string)one!],
    null => []
  };

  private static IEnumerable<KeyValuePair<string, JsonNode?>> Users => _jobs.Where(job => Steps(job.Value!).Any(step => (string?)step["uses"] == Action));

  /// <summary>The action comes right after the checkout, whose clean would delete an earlier build, and the job waits for the build.</summary>
  [Test]
  public void EveryUser_WaitsForTheBuild_AndUnpacksItAfterTheCheckout() {
    Assert.That(Users.Select(job => job.Key), Is.SupersetOf(new[] { "layer-core", "core-focus", "target-sweep" }));
    foreach (var (name, job) in Users) {
      var uses = Steps(job!).Select(step => (string?)step["uses"] ?? "").ToArray();
      Assert.That(Needs(job!), Does.Contain(BuildJob), name);
      Assert.That(Array.IndexOf(uses, Action), Is.EqualTo(Array.FindIndex(uses, use => use.StartsWith("actions/checkout@", StringComparison.Ordinal)) + 1), name);
    }
  }

  [Test]
  public void NoOtherJob_BuildsInRelease() {
    var builds = _jobs.Where(job => Steps(job.Value!).Any(step => Regex.IsMatch(Run(step), @"\bdotnet build\b"))).Select(job => job.Key);
    Assert.That(builds.Except(_ownBuild), Is.Empty, "unpack the shared build instead");
  }

  /// <summary>A test or a run without <c>--no-build</c> would build again, and with the sources newer than the build, all of it.</summary>
  [Test]
  public void EveryUser_TestsAndRunsWithoutBuilding() {
    foreach (var (name, job) in Users)
      foreach (var line in Steps(job!).SelectMany(step => Run(step).Split('\n')).Append((string?)job!["env"]?["TOOLING"] ?? ""))
        if (Regex.IsMatch(line, @"\bdotnet (test|run)\b"))
          Assert.That(line, Does.Contain("--no-build"), name);
  }

  /// <summary>The build is the gate for warnings, covers every operating system its users run on, and its failure wakes the train.</summary>
  [Test]
  public void TheBuild_TreatsWarningsAsErrors_AndTheTrainWaitsForIt() {
    var build = _jobs[BuildJob]!;
    Assert.That(Steps(build).Select(Run), Does.Contain("dotnet build Polypiler.slnx -c Release -warnaserror"));
    Assert.That(((JsonArray)build["strategy"]!["matrix"]!["os"]!).Select(os => (string)os!), Is.EqualTo(new[] { "ubuntu-latest", "windows-2025" }));
    Assert.That(Needs(_jobs["wake-train"]!), Does.Contain(BuildJob));
    Assert.That((string)build["if"]!, Is.EqualTo("${{ inputs.tier != 'push' || inputs.layers != '[]' }}"));
  }

  /// <summary>What the build job uploads is what the action downloads and unpacks.</summary>
  [Test]
  public void TheAction_UnpacksWhatTheBuildPacks() {
    var steps = Steps(Yaml(".github", "actions", "shared-build", "action.yml")["runs"]!);
    var upload = Steps(_jobs[BuildJob]!).Single(step => ((string?)step["uses"] ?? "").StartsWith("actions/upload-artifact@", StringComparison.Ordinal))["with"]!;
    var download = steps.Single(step => ((string?)step["uses"] ?? "").StartsWith("actions/download-artifact@", StringComparison.Ordinal))["with"]!;
    Assert.That((string)download["name"]!, Is.EqualTo((string)upload["name"]!));
    Assert.That(steps.Any(step => Run(step).Contains($"zstd -dc --long=27 {(string)upload["path"]!} | tar -xf -", StringComparison.Ordinal)));
  }

  /// <summary>The two parts of core-focus divide the tests, and only on Linux, where smoke runs it, is the fast tier left out.</summary>
  [Test]
  public void CoreFocus_DividesTheTests_AndLeavesTheFastTierToSmoke_OnLinuxOnly() {
    var job = _jobs["core-focus"]!;
    Assert.That(((JsonArray)job["strategy"]!["matrix"]!["part"]!).Select(part => (string)part!), Is.EqualTo(new[] { "backends", "rest" }));
    var run = Run(Steps(job).Single(step => (string?)step["name"] == "focus"));
    string Variable(string name) => Regex.Match(run, $"(?m)^{name}=\"([^\"]+)\"$").Groups[1].Value;
    var named = Variable("backends").Split('|');
    Assert.That(named, Is.Not.Empty.And.All.StartsWith("FullyQualifiedName~"));
    Assert.That(Variable("others").Split('&'), Is.EqualTo(named.Select(term => term.Replace("~", "!~", StringComparison.Ordinal))), "what one part names, the other leaves out");
    Assert.That(run, Does.Contain("if [ \"$RUNNER_OS\" = Linux ]; then filter=\"$filter&($slow)\"; fi"));

    var slow = TestFilter.Parse(Variable("slow"));
    string[] optOut = ["Slow", "EndToEnd", "OsIntegration", "ExternalInterop", "PolyglotInterop", "Performance"];
    foreach (var category in optOut)
      Assert.That(slow.Selects([category]), Is.True, category);
    Assert.That((slow.Selects([]), slow.Selects(["Layer.core"])), Is.EqualTo((false, false)), "the fast tier");
    var smoke = Yaml(".github", "workflows", "smoke.yml")["jobs"]!["smoke"]!;
    Assert.That(((string)smoke["uses"]!, smoke["with"]!["runs-on"] is null, smoke["with"]!["test-args"] is null),
      Is.EqualTo(("Hawkynt/RepositoryTemplate/.github/workflows/dotnet-smoke.yml@v1", true, true)), "smoke runs the shared fast tier on its default runner, Linux");
  }

}
