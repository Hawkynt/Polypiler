using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tests.Tooling.Ci;

/// <summary>
/// The coverage shards of <c>.github/workflows/ci.yml</c> (#1779): every unit test runs in exactly one
/// shard, of every category the coverage keeps, and the gate waits for every shard.
/// </summary>
[TestFixture]
public sealed class CoverageShardTests {

  private const string Prefix = "Polypiler.Tests.";

  private static readonly JsonObject _jobs = (JsonObject)YamlToJson.Read(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, ".github", "workflows", "ci.yml")), out _)!["jobs"]!;

  private static JsonObject Shard => (JsonObject)_jobs["coverage-shard"]!;

  /// <summary>
  /// The matrix entries: the shard's name, its namespaces, none for the shard of the rest, and the nested
  /// namespaces it leaves to another shard.
  /// </summary>
  private static (string Name, string[] Namespaces, string[] Without)[] Entries
    => [.. ((JsonArray)Shard["strategy"]!["matrix"]!["include"]!).Select(entry => (
      (string)entry!["shard"]!,
      ((string)entry["namespaces"]!).Split(' ', StringSplitOptions.RemoveEmptyEntries),
      ((string?)entry["without"] ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)))];

  private static string[] Sharded => ((string)Shard["env"]!["SHARDED"]!).Split(' ', StringSplitOptions.RemoveEmptyEntries);

  [Test]
  public void Sharded_IsTheNamespacesOfTheNamedShards_EachOnce() {
    var named = Entries.SelectMany(entry => entry.Namespaces).ToArray();
    Assert.That(named, Is.Unique);
    Assert.That(Sharded, Is.EquivalentTo(named.Where(name => !IsNested(name))));
    Assert.That(Entries.SelectMany(entry => entry.Without), Is.EquivalentTo(named.Where(IsNested)), "a nested namespace is left out by its parent's shard");
    Assert.That(Entries.Count(entry => entry.Namespaces.Length == 0), Is.EqualTo(1), "exactly one shard runs the rest");
  }

  /// <summary>Test design 4: each namespace a shard names holds tests, and no name is the start of another.</summary>
  [Test]
  public void TheNamedNamespaces_HoldTests_AndAreDistinct() {
    var spaces = TestNames().Where(test => test.StartsWith(Prefix, StringComparison.Ordinal)).Select(Top).ToHashSet(StringComparer.Ordinal);
    Assert.That(Sharded.Where(name => !spaces.Contains(name)), Is.Empty, "a shard names a namespace without tests");
    Assert.That(Sharded.Where(IsNested), Is.Empty, "SHARDED names a nested namespace, which the rest would run twice");
    var tests = TestNames().ToArray();
    Assert.That(Entries.SelectMany(entry => entry.Namespaces).Where(name => !tests.Any(test => In(test, name))), Is.Empty, "a shard names a namespace without tests");
  }

  /// <summary>
  /// Test design 1 and 2: the filters the shard step builds, applied to the full name of every test of
  /// this assembly, select each test once.
  /// </summary>
  [Test]
  public void EveryTest_RunsInExactlyOneShard() {
    var entries = Entries;
    var unrun = new List<string>();
    var twice = new List<string>();
    foreach (var test in TestNames()) {
      var shards = entries.Count(entry => entry.Namespaces.Length == 0
        ? Sharded.All(space => !In(test, space))
        : entry.Namespaces.Any(space => In(test, space)) && !entry.Without.Any(space => In(test, space)));
      if (shards == 0)
        unrun.Add(test);
      else if (shards > 1)
        twice.Add(test);
    }

    Assert.That((unrun, twice), Is.EqualTo((new List<string>(), new List<string>())));
  }

  /// <summary>The step builds those filters from the matrix, and keeps the categories the single run kept.</summary>
  [Test]
  public void TheTestStep_BuildsTheFiltersFromTheMatrix() {
    var step = ((JsonArray)Shard["steps"]!).OfType<JsonObject>().Single(step => (string?)step["name"] == "Test with coverage");
    var run = (string)step["run"]!;
    Assert.That(run, Does.Contain("kept=\"TestCategory!=Sweep&TestCategory!=Exhaustive\""));
    Assert.That(run, Does.Contain("for space in $NAMESPACES; do printf '|FullyQualifiedName~Polypiler.Tests.%s.' \"$space\"; done"));
    Assert.That(run, Does.Contain("for space in $SHARDED; do printf 'FullyQualifiedName!~Polypiler.Tests.%s.&' \"$space\"; done"));
    Assert.That(run, Does.Contain("--filter \"$filter\" --collect:\"XPlat Code Coverage;Format=json,cobertura\""));
    Assert.That(run, Does.Contain("filter=\"(${selected#|})&$(for space in $WITHOUT; do printf 'FullyQualifiedName!~Polypiler.Tests.%s.&' \"$space\"; done)$kept\""));
    Assert.That((string)Shard["env"]!["NAMESPACES"]!, Is.EqualTo("${{ matrix.namespaces }}"));
    Assert.That((string)Shard["env"]!["WITHOUT"]!, Is.EqualTo("${{ matrix.without }}"));
  }

  /// <summary>Test design 2: the gate waits for every shard, runs when one failed, and expects a report of each.</summary>
  [Test]
  public void TheGate_ExpectsEveryShard() {
    var gate = (JsonObject)_jobs["coverage-gate"]!;
    Assert.That(((string)gate["name"]!, (string)gate["needs"]!, (string)gate["if"]!), Is.EqualTo(("coverage gate", "coverage-shard", "${{ !cancelled() && inputs.tier != 'push' }}")));
    Assert.That((string)gate["env"]!["SHARDS"]!, Is.EqualTo(Entries.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    Assert.That(((string)gate["env"]!["MIN_LINE"]!, (string)gate["env"]!["MIN_BRANCH"]!), Is.EqualTo(("95", "95")));
    var steps = ((JsonArray)gate["steps"]!).OfType<JsonObject>().ToArray();
    Assert.That((string)steps[0]["if"]!, Is.EqualTo("${{ needs.coverage-shard.result != 'success' }}"));
    Assert.That(steps.Select(step => (string?)step["run"] ?? "").Any(run => run.Contains("ci coverage --reports coverage --shards \"$SHARDS\" --min-line \"$MIN_LINE\" --min-branch \"$MIN_BRANCH\"", StringComparison.Ordinal)));
  }

  private static bool IsNested(string name) => name.Contains('.', StringComparison.Ordinal);

  /// <summary>Whether the filter term of the namespace matches the test, as <c>FullyQualifiedName~</c> does: anywhere in the name.</summary>
  private static bool In(string test, string space) => test.Contains($"{Prefix}{space}.", StringComparison.Ordinal);

  private static string Top(string test) => test[Prefix.Length..].Split('.')[0];

  /// <summary>The full name of every test method of this assembly, of any namespace, as the filter matches it.</summary>
  internal static IEnumerable<string> TestNames()
    => typeof(CoverageShardTests).Assembly.GetTypes()
      .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public)
        .Where(method => method.GetCustomAttributes().Any(attribute => attribute is TestAttribute or TestCaseAttribute or TestCaseSourceAttribute or TheoryAttribute))
        .Select(method => $"{type.FullName}.{method.Name}"))
      .Distinct(StringComparer.Ordinal);

}
