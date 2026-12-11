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
/// copied into the workspace under the same path, and a <c>polypiler search</c> line that names no catalogue gets
/// <c>--catalog tests/fixtures/cli/search/catalog</c> right after the command word, before any <c>--</c>.
/// </summary>
[Binding, Scope(Feature = "polypiler search")]
public sealed class SearchSteps(PolypilerRunner polypiler, ScenarioWorkspace workspace, CommandLog log) {

  private const string Fixtures = "tests/fixtures/cli/search";

  /// <summary>Copies the fixtures into the workspace.</summary>
  [BeforeScenario(Order = 100)]
  public void CopyTheFixtures() {
    foreach (var file in Directory.GetFiles(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "cli", "search"), "*", SearchOption.AllDirectories))
      workspace.Write(Path.GetRelativePath(PrototypeFixture.RepositoryRoot, file).Replace('\\', '/'), File.ReadAllText(file));
  }

  /// <summary>Runs a <c>polypiler search</c> line against the fixture catalogue unless it names one.</summary>
  [When(@"^I run ""(polypiler search .*)""$")]
  public void Run(string line) {
    var words = CommandLine.Split(line).Skip(1).ToList();
    if (!words.Contains("--catalog"))
      words.InsertRange(1, ["--catalog", Fixtures + "/catalog"]);
    polypiler.Run([.. words]);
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
