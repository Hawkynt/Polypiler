using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Catalog.Naming;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Licensing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Catalog;

/// <summary>
/// The steps of <c>tests/features/catalog/cat-naming.feature</c> (#601): selectors resolved and IDs mapped in process,
/// and <c>polypiler-tooling catalog list</c> and <c>catalog build</c> run as the real executable. A build runs in a
/// temporary tree: the licence policy, pin table, schema, language and type documents of
/// <c>tests/fixtures/catalog/store/tree-a</c>, the documents of <c>tests/fixtures/catalog/naming/spec</c> and the
/// overlay of the scenario. The shared steps check the exit code and standard error.
/// </summary>
[Binding, Scope(Feature = "Catalogue selectors and target names")]
public sealed class CatalogNamingSteps(CommandLog log) : IDisposable {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;
  private static readonly string _naming = Path.Combine(_root, "tests", "fixtures", "catalog", "naming");

  private static readonly Lazy<ILicenceRules> _rules = new(() => new PolicyLicenceRules(LicencePolicy.Load(Path.Combine(_root, "tooling", "licensing", "policy.yaml"))));

  private string _directory = "";
  private string? _tree;
  private Polypiler.Catalog.Catalog? _catalog;
  private Selection? _selection;
  private TargetName? _name;

  /// <summary>Deletes the tree of a build scenario.</summary>
  public void Dispose() {
    if (this._tree is not null)
      Directory.Delete(this._tree, true);
  }

  private static string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

  [Given("^the catalogue " + StepText.Quoted + "$")]
  public void Catalogue(string path) {
    var result = CatalogLoader.Load(Full(path), _rules.Value);
    Assert.That(result.Problems, Is.Empty, string.Join("\n", result.Problems));
    this._catalog = result.Catalog;
    this._directory = Path.GetDirectoryName(Full(path))!;
  }

  [Given("^the catalogue " + StepText.Quoted + " with the entries " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void Overlay(string overlay, string first, string second) {
    this.Tree();
    Copy(Full(overlay), this._tree!);
    foreach (var id in new[] { first, second })
      Assert.That(File.Exists(Path.Combine(this._tree!, "spec", "catalog", Path.Combine(id.Split('.')) + ".yaml")), Is.True, $"the tree has a document of '{id}'");
  }

  [Given("^the catalogue " + StepText.Quoted + " built from its documents$")]
  public void BuiltFrom(string path) {
    this.Tree();
    Directory.CreateDirectory(Path.Combine(this._tree!, "catalog"));
    File.Copy(Path.Combine(Full(path), CatalogLoader.IndexFile), Path.Combine(this._tree!, "catalog", CatalogLoader.IndexFile));
  }

  /// <summary>The temporary tree: what a build needs of tree-a, without its catalogue, and the naming documents.</summary>
  private void Tree() {
    this._tree = Directory.CreateTempSubdirectory("polypiler-cat-naming-").FullName;
    var treeA = Full("tests/fixtures/catalog/store/tree-a");
    foreach (var part in new[] { "tooling", "spec/languages", "spec/types", "spec/schemas" })
      Copy(Path.Combine(treeA, part), Path.Combine(this._tree, part));
    Copy(Path.Combine(_naming, "spec"), Path.Combine(this._tree, "spec"));
    this._directory = this._tree;
  }

  private static void Copy(string source, string target) {
    foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories)) {
      var to = Path.Combine(target, Path.GetRelativePath(source, file));
      Directory.CreateDirectory(Path.GetDirectoryName(to)!);
      File.Copy(file, to, true);
    }
  }

  [When("^the selector " + StepText.Quoted + " is resolved$")]
  public void Resolve(string text) {
    Assert.That(Selector.TryParse(text, out var selector, out var reason), Is.True, reason);
    this._selection = SelectorResolver.Resolve(this._catalog!, selector);
  }

  [When("^" + StepText.Quoted + " is mapped for " + StepText.Quoted + "$")]
  public void Map(string id, string language) => this._name = TargetNameMapper.Map(AlgorithmId.Parse(id), language);

  [When("^" + StepText.Quoted + " runs$")]
  public void Runs(string line) {
    var words = CommandLine.Split(line).ToArray();
    Assert.That(words[0], Is.EqualTo("polypiler-tooling"));
    log.Add(Toolchain.Tooling(this._directory, words[1..]));
  }

  [Then(@"^the selection kind is (\w+) and it contains (\d+) entries$")]
  public void Kind(string kind, int count) {
    Assert.That(this._selection!.Kind.ToString(), Is.EqualTo(kind));
    Assert.That(this._selection.Entries, Has.Length.EqualTo(count));
    Assert.That(this._selection.Entries.Select(entry => entry.Id), Is.Ordered);
  }

  [Then("^its namespace is " + StepText.Quoted + "$")]
  public void Namespace(string expected) => Assert.That(this._selection!.Namespace, Is.EqualTo(expected));

  [Then("^the rendered name is " + StepText.Quoted + "$")]
  public void Rendered(string expected) => Assert.That(this._name!.Rendered, Is.EqualTo(expected));

}
