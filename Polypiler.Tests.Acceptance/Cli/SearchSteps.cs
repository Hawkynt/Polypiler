using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cli;

/// <summary>
/// The steps of <c>tests/features/infra/cli-search.feature</c> (#636): the fixtures of <c>tests/fixtures/cli/search</c> are
/// copied into the workspace under the same path, and the fixture catalogue is the workspace's <c>catalog/index.json</c>, the
/// one <c>polypiler search</c> finds without <c>--catalog</c> - the same catalogue as
/// <c>--catalog tests/fixtures/cli/search/catalog</c>.
/// </summary>
[Binding, Scope(Feature = "polypiler search")]
public sealed class SearchSteps(ScenarioWorkspace workspace, CommandLog log) {

  private const string Fixtures = "tests/fixtures/cli/search";

  /// <summary>Copies the fixtures into the workspace.</summary>
  [BeforeScenario(Order = 100)]
  public void CopyTheFixtures() {
    foreach (var file in Directory.GetFiles(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "cli", "search"), "*", SearchOption.AllDirectories))
      workspace.Write(Path.GetRelativePath(PrototypeFixture.RepositoryRoot, file).Replace('\\', '/'), File.ReadAllText(file));
    workspace.Write("catalog/index.json", File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "cli", "search", "catalog", "index.json")));
  }

  [Then(@"^stdout line (\d+) is " + StepText.Quoted + "$")]
  public void Line(int number, string text) => Assert.That(Lines()[number - 1], Is.EqualTo(StepText.Unescape(text)));

  [Then("^the result IDs in order are (.+)$")]
  public void Ids(string list) {
    var expected = list.Split(", ").Select(item => item.Trim('"')).ToArray();
    var lines = Lines();
    Assert.That(lines[^1], Is.EqualTo($"{expected.Length} result(s)"));
    Assert.That(lines[..^1].Select(line => line[..line.IndexOf(' ', StringComparison.Ordinal)]), Is.EqualTo(expected));
  }

  private string[] Lines() => log.Last.Stdout.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

}
