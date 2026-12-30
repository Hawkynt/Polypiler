using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Licensing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Catalog;

/// <summary>
/// The steps of <c>tests/features/catalog/cat-model.feature</c> (#291): the fixtures of
/// <c>tests/fixtures/catalog/model</c> loaded with the repository's licence policy, and <c>polypiler-tooling catalog check</c>
/// run as the real executable in the repository.
/// </summary>
[Binding, Scope(Feature = "Catalogue model and loader")]
public sealed class CatalogModelSteps(CommandLog log) : IDisposable {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;

  private static readonly Lazy<ILicenceRules> _rules = new(() => new PolicyLicenceRules(LicencePolicy.Load(Path.Combine(_root, "tooling", "licensing", "policy.yaml"))));

  private string _path = "";
  private string? _scratch;
  private CatalogLoadResult? _result;
  private bool _parsed;
  private (string? First, string? Second) _sources;

  private static string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

  /// <summary>Deletes the scratch copy of a scenario that edited the good catalogue.</summary>
  public void Dispose() {
    if (this._scratch is not null)
      Directory.Delete(this._scratch, true);
  }

  [Given("^the catalogue directory " + StepText.Quoted + "$")]
  public void CatalogueDirectory(string path) => this._path = Full(path);

  [Given("^the catalogue directory " + StepText.Quoted + " where checksum.adler32 has licence " + StepText.Quoted + " and redistribution " + StepText.Quoted + "$")]
  public void CatalogueDirectoryWhere(string path, string licence, string redistribution) {
    this._path = Full(path);
    var adler = Index(this._path)["entries"]!.AsArray().Single(entry => (string?)entry!["id"] == "checksum.adler32")!;
    Assert.That(((string?)adler["licence"], (string?)adler["redistribution"]), Is.EqualTo((licence, redistribution)));
  }

  [Given("^the catalogue directory " + StepText.Quoted + @" whose index has schemaVersion (\d+)$")]
  public void CatalogueDirectoryOfVersion(string path, int version) {
    this._path = Full(path);
    Assert.That((int?)Index(this._path)["schemaVersion"], Is.EqualTo(version));
  }

  private static JsonNode Index(string directory) => JsonNode.Parse(File.ReadAllText(Path.Combine(directory, CatalogLoader.IndexFile)))!;

  /// <summary>A copy of the good catalogue whose <c>checksum.adler32</c> has another licence and redistribution.</summary>
  [Given("^an entry with licence " + StepText.Quoted + " and redistribution " + StepText.Quoted + "$")]
  public void EntryWithLicence(string licence, string redistribution) {
    this._scratch = Directory.CreateTempSubdirectory("polypiler-cat-model-").FullName;
    var good = Full("tests/fixtures/catalog/model/good");
    foreach (var file in Directory.GetFiles(good, "*", SearchOption.AllDirectories)) {
      var target = Path.Combine(this._scratch, Path.GetRelativePath(good, file));
      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Copy(file, target);
    }

    var index = Index(this._scratch);
    var adler = index["entries"]!.AsArray().Single(entry => (string?)entry!["id"] == "checksum.adler32")!;
    adler["licence"] = licence;
    adler["redistribution"] = redistribution;
    File.WriteAllText(Path.Combine(this._scratch, CatalogLoader.IndexFile), index.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    this._path = this._scratch;
  }

  [When("^it is loaded with the repository's licence policy$")]
  [When("^it is loaded$")]
  [When("^the catalogue is loaded$")]
  public void Load() => this._result = CatalogLoader.Load(this._path, _rules.Value);

  [When("^" + StepText.Quoted + " runs$")]
  public void Runs(string line) {
    var words = CommandLine.Split(line).ToArray();
    Assert.That(words[0], Is.EqualTo("polypiler-tooling"));
    log.Add(Toolchain.Tooling(_root, words[1..]));
  }

  [When("^" + StepText.Quoted + " is parsed as an AlgorithmId$")]
  public void Parse(string text) => this._parsed = AlgorithmId.TryParse(text, out _);

  [Then(@"^there are no problems and (\d+) entries in the order (.+)$")]
  public void Entries(int count, string order) {
    Assert.That(this._result!.Problems, Is.Empty, string.Join("\n", this._result.Problems));
    Assert.That(this._result.Catalog!.Entries.Select(entry => entry.Id.Value), Is.EqualTo(order.Split(", ")));
    Assert.That(this._result.Catalog.Entries, Has.Length.EqualTo(count));
  }

  private CatalogEntry Entry(string id) => this._result!.Catalog!.Find(AlgorithmId.Parse(id))!;

  [Then("^entry " + StepText.Quoted + @" has (\d+) vectors, the second with input ([0-9A-F]+) and output ([0-9A-F]+) of origin (\w+)$")]
  public void Vectors(string id, int count, string input, string output, string origin) {
    var vectors = this.Entry(id).Vectors;
    Assert.That(vectors, Has.Length.EqualTo(count));
    Assert.That((Convert.ToHexString(vectors[1].Input.Span), Convert.ToHexString(vectors[1].Output.Span), vectors[1].Origin.ToString()), Is.EqualTo((input, output, origin)));
  }

  [Then("^entry " + StepText.Quoted + " has source commit " + StepText.Quoted + " and path " + StepText.Quoted + "$")]
  public void Source(string id, string commit, string path) {
    var source = this.Entry(id).Source;
    Assert.That((source.Commit, source.Path), Is.EqualTo((commit, path)));
  }

  [Then("^its SourceUse is (\\w+), its OutputLicence is " + StepText.Quoted + " and Redistributable is (true|false)$")]
  public void Use(string use, string output, bool redistributable) {
    Assert.That(this._result!.Problems, Is.Empty, string.Join("\n", this._result.Problems));
    var adler = this.Entry("checksum.adler32");
    Assert.That((adler.SourceUse.ToString(), adler.OutputLicence, adler.Redistributable), Is.EqualTo((use, output, redistributable)));
  }

  [Then("^the result is (accepted|rejected)$")]
  public void Result(string result) => Assert.That(this._parsed, Is.EqualTo(result == "accepted"));

  [Then("^Catalog is null and the only problem has rule " + StepText.Quoted + "$")]
  public void OnlyProblem(string rule) {
    Assert.That(this._result!.Catalog, Is.Null);
    Assert.That(this._result.Problems.Single().Rule, Is.EqualTo(rule));
  }

  /// <summary>The repository is such a tree: its pin table lists the one repository and not the other.</summary>
  [Given("^the good catalogue inside a tree whose " + StepText.Quoted + " lists " + StepText.Quoted + " and not " + StepText.Quoted + "$")]
  public void GoodInTree(string corpus, string listed, string unlisted) {
    var text = File.ReadAllText(Full(corpus)).ReplaceLineEndings("\n");
    Assert.That((text.Contains($"name: {listed}\n", StringComparison.Ordinal), text.Contains($"name: {unlisted}\n", StringComparison.Ordinal)), Is.EqualTo((true, false)));
    this._path = Full("tests/fixtures/catalog/model/good");
    this.Load();
    Assert.That(this._result!.Catalog!.TreeRoot, Is.EqualTo(_root));
  }

  [When("^the sources of " + StepText.Quoted + " and " + StepText.Quoted + " are resolved$")]
  public void Resolve(string first, string second) {
    var catalog = this._result!.Catalog!;
    this._sources = (catalog.ResolveSource(this.Entry(first)), catalog.ResolveSource(this.Entry(second)));
  }

  [Then("^the first is " + StepText.Quoted + " under the tree root$")]
  public void First(string path) => Assert.That(this._sources.First, Is.EqualTo(Full(path)));

  [Then("^the second is " + StepText.Quoted + " under the tree root, or null when that file is absent$")]
  public void Second(string path) => Assert.That(this._sources.Second, Is.EqualTo(File.Exists(Full(path)) ? Full(path) : null));

}
