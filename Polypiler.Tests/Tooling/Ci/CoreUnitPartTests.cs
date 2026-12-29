using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tests.Tooling.Ci;

/// <summary>
/// The two halves of the unit tests in the job <c>layer-core</c> of <c>.github/workflows/ci.yml</c>
/// (#3486): every unit test runs in exactly one, and both keep the same categories.
/// </summary>
[TestFixture]
public sealed class CoreUnitPartTests {

  private static readonly JsonObject _job = (JsonObject)YamlToJson.Read(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, ".github", "workflows", "ci.yml")), out _)!["jobs"]!["layer-core"]!;

  private static JsonObject Step(string name) => ((JsonArray)_job["steps"]!).OfType<JsonObject>().Single(step => (string?)step["name"] == name);

  private static string Filter(string step) => Regex.Match((string)Step(step)["run"]!, "--filter \"([^\"]+)\"").Groups[1].Value;

  private static string[] Terms(string filter, string operation)
    => [.. Regex.Matches(filter, $"FullyQualifiedName{Regex.Escape(operation)}([A-Za-z.]+)").Select(match => match.Groups[1].Value)];

  [Test]
  public void EveryUnitTest_RunsInExactlyOneHalf() {
    var named = Terms(Filter("test-backends"), "~");
    var others = Terms(Filter("test"), "!~");
    Assert.That(named, Is.Not.Empty);
    Assert.That(others, Is.EquivalentTo(named), "what one half names, the other leaves out");
    var tests = CoverageShardTests.TestNames().ToArray();
    var first = tests.Count(test => named.Any(space => test.Contains(space, StringComparison.Ordinal)));
    Assert.That((first > 0, first < tests.Length), Is.EqualTo((true, true)), "both halves hold tests");
  }

  [Test]
  public void TheHalves_KeepTheSameCategories() {
    static string Categories(string filter) => filter[filter.IndexOf("(TestCategory", StringComparison.Ordinal)..];
    Assert.That(Categories(Filter("test-backends")), Is.EqualTo(Categories(Filter("test"))));
  }

  /// <summary>Each half is a part of the matrix on every OS, and its step runs in that part.</summary>
  [Test]
  public void TheMatrix_RunsBothHalves() {
    var parts = ((JsonArray)_job["strategy"]!["matrix"]!["part"]!).Select(part => (string)part!).ToArray();
    Assert.That(parts, Is.SupersetOf(new[] { "unit", "unit-backends" }));
    Assert.That((string)Step("test")["if"]!, Is.EqualTo("matrix.part == 'unit' || matrix.part == 'acceptance'"));
    Assert.That((string)Step("test-backends")["if"]!, Is.EqualTo("matrix.part == 'unit-backends'"));
  }

  /// <summary>The acceptance tests share the step of the second half: none of them may be in a namespace it leaves out.</summary>
  [Test]
  public void TheNamedNamespaces_HoldNoAcceptanceTest()
    => Assert.That(Terms(Filter("test"), "!~").Where(space => space.StartsWith("Polypiler.Tests.Acceptance.", StringComparison.Ordinal)), Is.Empty);

}
