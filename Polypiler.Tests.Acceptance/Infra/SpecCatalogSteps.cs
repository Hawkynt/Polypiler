using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Steps;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/spec-catalog.feature</c>. The scenario's workspace stands in for
/// the repository: it holds the family's schema, the corpus manifest the rule <c>pin-matches-corpus</c>
/// reads, the licence policy of <c>copyleft-obligation</c> and the language and type documents the seed
/// entry refers to; the real <c>polypiler-tooling</c> validates the tree there.
/// </summary>
[Binding, Scope(Feature = "Schema and validator for spec/catalog/")]
public sealed class SpecCatalogSteps(ScenarioWorkspace workspace, CommandLog log) {

  private const string Seed = "spec/catalog/checksum/adler32.yaml";

  private static readonly string _root = PrototypeFixture.RepositoryRoot;

  private static readonly string[] _references = ["spec/languages/javascript/language.yaml", "spec/types/integer/u32.yaml"];

  private string _fixture = "";

  /// <summary>Puts the schema, the corpus manifest and the licence policy where the tool looks for them from the workspace.</summary>
  [BeforeScenario]
  public void CopyRepositoryFiles() {
    foreach (var path in new[] { "spec/schemas/catalog.schema.json", "tooling/corpus/corpus.yaml", "tooling/licensing/policy.yaml", "tooling/licensing/DECISIONS.md" })
      workspace.Copy(Path.Combine(_root, path), path);
  }

  /// <summary>Copies a fixture tree into the workspace under the same relative path.</summary>
  [Given("^the spec tree " + StepText.Quoted + "$")]
  public void SpecTree(string tree) {
    var source = Path.Combine(_root, tree);
    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
      workspace.Copy(file, $"{tree}/{Relative(source, file)}");
  }

  /// <summary>Writes the seed entry into <c>spec/catalog/</c> with its redistribution changed, beside the documents it refers to.</summary>
  [Given("^the seed entry with redistribution changed to " + StepText.Quoted + " and its artifacts list unchanged$")]
  public void ChangedSeed(string redistribution) {
    this.References();
    var text = File.ReadAllText(Path.Combine(_root, Seed));
    Assert.That(text, Does.Contain("redistribution: notice-required"));
    workspace.Write(Seed, text.Replace("redistribution: notice-required", "redistribution: " + redistribution, StringComparison.Ordinal));
  }

  /// <summary>Remembers a fixture of <c>invalid/</c>: an entry, or a folder that is a whole spec tree.</summary>
  [Given("^the spec fixture " + StepText.Quoted + "$")]
  public void SpecFixture(string fixture) {
    Assert.That(Path.Exists(Path.Combine(_root, fixture)), fixture);
    this._fixture = fixture;
  }

  /// <summary>Builds <c>spec/</c> in the workspace from the fixture - an entry at the seed's place, a folder as it is - with the documents it refers to, and runs the line.</summary>
  [When("^I run " + StepText.Quoted + " on a tree containing only that fixture and the valid documents it refers to$")]
  public void RunOnFixture(string line) {
    this.References();
    var source = Path.Combine(_root, this._fixture);
    if (File.Exists(source))
      workspace.Copy(source, Seed);
    else
      foreach (var file in Directory.EnumerateFiles(source, "*.yaml", SearchOption.AllDirectories))
        workspace.Copy(file, $"spec/{Relative(source, file)}");

    var (_, arguments) = CommandSteps.Route([.. CommandLine.Split(line)]);
    log.Add(Toolchain.Tooling(workspace.Path, arguments));
  }

  /// <summary>Checks the last line of standard output.</summary>
  [Then("^the last output line is " + StepText.Quoted + "$")]
  public void LastOutputLine(string text)
    => Assert.That(CommandSteps.WithoutTrailingNewline(log.Last.Stdout).Split('\n')[^1].TrimEnd('\r'), Is.EqualTo(StepText.Unescape(text)), log.Last.Output);

  private void References() {
    foreach (var path in _references)
      workspace.Copy(Path.Combine(_root, path), path);
  }

  private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');

}
