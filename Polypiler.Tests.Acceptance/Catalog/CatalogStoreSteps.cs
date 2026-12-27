using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Catalog.Store;
using Polypiler.Tooling.Licensing;
using Polypiler.Tooling.Spec;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Catalog;

/// <summary>
/// The steps of <c>tests/features/catalog/cat-store.feature</c> (#602): a copy of <c>tests/fixtures/catalog/store/tree-a</c>
/// with another fixture tree laid over it, in a temporary directory, and <c>polypiler-tooling catalog build</c> run in it
/// as the real executable. Hashes are SHA-256 of the files, computed here and never by the builder.
/// </summary>
[Binding, Scope(Feature = "Catalogue index build")]
public sealed class CatalogStoreSteps(CommandLog log) : IDisposable {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "catalog", "store");

  private readonly List<string> _hashes = [];
  private string? _tree;
  private string? _before;
  private IndexBuildResult? _built;

  private string Tree => this._tree ?? throw new InvalidOperationException("no tree was given");

  private string Index => Path.Combine(this.Tree, "catalog", "index.json");

  /// <summary>Deletes the tree of the scenario.</summary>
  public void Dispose() {
    if (this._tree is not null)
      Directory.Delete(this._tree, true);
  }

  private static string Sha256(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

  private void Lay(string fixture) {
    this._tree ??= Directory.CreateTempSubdirectory("polypiler-cat-store-").FullName;
    var source = Path.Combine(PrototypeFixture.RepositoryRoot, fixture.Replace('/', Path.DirectorySeparatorChar));
    foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories)) {
      var target = Path.Combine(this.Tree, Path.GetRelativePath(source, file));
      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Copy(file, target, true);
    }
  }

  private void Given(string fixture) {
    this.Lay("tests/fixtures/catalog/store/tree-a");
    if (Path.GetFileName(fixture) != "tree-a")
      this.Lay(fixture);
    this._before = File.Exists(this.Index) ? Sha256(this.Index) : null;
  }

  [Given("^the tree " + StepText.Quoted + " without its index.json$")]
  public void TreeWithoutIndex(string fixture) {
    this.Given(fixture);
    File.Delete(this.Index);
    this._before = null;
  }

  [Given("^the tree " + StepText.Quoted + "$")]
  public void GivenTree(string fixture) => this.Given(fixture);

  [Given("^the tree " + StepText.Quoted + " with the extra file " + StepText.Quoted + "$")]
  public void TreeWithExtraFile(string fixture, string extra) {
    this.Given(fixture);
    Assert.That(File.Exists(Path.Combine(_fixtures, "tree-a", extra.Replace('/', Path.DirectorySeparatorChar))), Is.False, "tree-a holds no such file");
    Assert.That(File.Exists(Path.Combine(this.Tree, extra.Replace('/', Path.DirectorySeparatorChar))), Is.True);
  }

  private void Run(string line) {
    var words = CommandLine.Split(line).ToArray();
    Assert.That(words[0], Is.EqualTo("polypiler-tooling"));
    log.Add(Toolchain.Tooling(this.Tree, words[1..]));
  }

  [When("^" + StepText.Quoted + " runs twice in that tree$")]
  public void RunsTwice(string line) {
    for (var run = 0; run < 2; ++run) {
      this.Run(line);
      this._hashes.Add(File.Exists(this.Index) ? Sha256(this.Index) : "");
    }
  }

  [When("^" + StepText.Quoted + " runs in that tree$")]
  public void RunsInTree(string line) => this.Run(line);

  [Then("^both runs exit 0 and print " + StepText.Quoted + "$")]
  public void BothRuns(string line) {
    Assert.That(log.Commands, Has.Count.EqualTo(2));
    foreach (var command in log.Commands) {
      Assert.That(command.ExitCode, Is.EqualTo(0), command.Stderr);
      Assert.That(command.Stdout.ReplaceLineEndings("\n"), Is.EqualTo(line + "\n"));
    }
  }

  [Then("^the SHA-256 of catalog/index.json is the same after both runs and equals that of the expected index$")]
  public void SameHash() {
    var expected = Sha256(Path.Combine(_fixtures, "tree-a", "catalog", "index.json"));
    Assert.That(this._hashes, Is.EqualTo(new[] { expected, expected }));
  }

  [Then("^the index lists " + StepText.Quoted + " before " + StepText.Quoted + " and does not contain " + StepText.Quoted + "$")]
  public void Lists(string first, string second, string absent) {
    var ids = JsonNode.Parse(File.ReadAllText(this.Index))!["entries"]!.AsArray().Select(entry => (string)entry!["id"]!).ToList();
    Assert.That(ids.IndexOf(first), Is.GreaterThanOrEqualTo(0).And.LessThan(ids.IndexOf(second)));
    Assert.That(ids, Does.Not.Contain(absent));
  }

  [Then("^entry " + StepText.Quoted + @" has the target (\w+)/([\w-]+) in state " + StepText.Quoted + "$")]
  public void Target(string id, string language, string profile, string state) {
    var entry = JsonNode.Parse(File.ReadAllText(this.Index))!["entries"]!.AsArray().Single(item => (string?)item!["id"] == id)!;
    Assert.That(entry["targets"]!.AsArray().Select(target => $"{target!["language"]}/{target["profile"]}/{target["state"]}"), Does.Contain($"{language}/{profile}/{state}"));
  }

  [Then("^catalog/index.json has the same SHA-256 as before$")]
  public void Unchanged() => Assert.That(Sha256(this.Index), Is.EqualTo(this._before));

  [Then("^no index.json is written$")]
  public void NothingWritten() {
    Assert.That(File.Exists(this.Index) ? Sha256(this.Index) : null, Is.EqualTo(this._before));
    Assert.That(Directory.GetFiles(Path.Combine(this.Tree, "catalog"), "index.json*"), Has.Length.EqualTo(this._before is null ? 0 : 1));
  }

  [Given(@"^a document whose first vector has an input of (\d+) bytes$")]
  public void BigDocument(int bytes) {
    this.Given("tests/fixtures/catalog/store/tree-a");
    var document = Path.Combine(this.Tree, "spec", "catalog", "demo", "arithmetic", "sum32.yaml");
    var text = File.ReadAllText(document);
    Assert.That(text, Does.Contain("input: \"0000000100000002\""));
    File.WriteAllText(document, text.Replace("input: \"0000000100000002\"", $"input: \"{string.Concat(Enumerable.Repeat("00", bytes))}\"", StringComparison.Ordinal));
  }

  [When("^the index is built$")]
  public void Build() {
    var policy = LicencePolicy.Load(Path.Combine(this.Tree, "tooling", "licensing", "policy.yaml"));
    this._built = new CatalogIndexBuilder(new PolicyLicenceRules(policy)).Build(SpecTree.Load(Path.Combine(this.Tree, "spec")), Path.Combine(this.Tree, "catalog"));
  }

  [Then("^the build succeeds$")]
  public void Succeeds() {
    Assert.That(this._built!.Problems, Is.Empty, string.Join("\n", this._built.Problems));
    Assert.That(this._built.IndexJson, Is.Not.Null);
  }

  [Then("^the build fails with " + StepText.Quoted + "$")]
  public void Fails(string reason) {
    Assert.That(this._built!.IndexJson, Is.Null);
    Assert.That(this._built.Problems.Select(problem => problem.Message), Is.EqualTo(new[] { reason }));
  }

}
