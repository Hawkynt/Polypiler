using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog.Import;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Catalog;

/// <summary>
/// The steps of <c>tests/features/catalog/cat-import-tool.feature</c> (#600): a temporary tree with the licence policy,
/// the corpus manifest, the toolchain lock, the extractor scripts and the import fixtures, in which
/// <c>polypiler-tooling catalog import</c> runs as the real executable. The upstream file of the Cipher scenarios is
/// taken from the imported corpus of the checkout (<c>polypiler-tooling corpus import</c>) and never committed.
/// </summary>
[Binding, Scope(Feature = "Import a source family into the catalogue")]
public sealed class CatalogImportSteps(CommandLog log) : IDisposable {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;

  private string? _tree;
  private string? _family;
  private string? _document;
  private string? _upstream;

  private string Tree => this._tree ??= this.Make();

  private string Family => this._family ?? throw new InvalidOperationException("no family descriptor was given");

  private CatalogDocument Document => CatalogDocument.Parse(File.ReadAllText(this.PathOf(this._document ?? throw new InvalidOperationException("no document was named"))));

  /// <summary>Deletes the tree of the scenario.</summary>
  public void Dispose() {
    if (this._tree is not null)
      Directory.Delete(this._tree, true);
  }

  private string PathOf(string relative) => Path.Combine(this.Tree, relative.Replace('/', Path.DirectorySeparatorChar));

  private static void Copy(string from, string to) {
    if (File.Exists(from)) {
      Directory.CreateDirectory(Path.GetDirectoryName(to)!);
      File.Copy(from, to, true);
      return;
    }

    foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
      Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
  }

  private string Make() {
    var tree = Directory.CreateTempSubdirectory("polypiler-cat-import-").FullName;
    foreach (var part in new[] { "tooling/licensing", "tooling/corpus/corpus.yaml", ToolchainLock.RepositoryPath, "tooling/catalog", "tests/fixtures/catalog/import", "tests/fixtures/infra/cipher-mini" })
      Copy(Path.Combine(_root, part.Replace('/', Path.DirectorySeparatorChar)), Path.Combine(tree, part.Replace('/', Path.DirectorySeparatorChar)));
    return tree;
  }

  /// <summary>Makes the scenario inconclusive when the toolchain is missing or the host's sandbox cannot isolate it.</summary>
  private static void Requires(string toolchain) {
    if (RunnerTesting.Toolchains.Resolve(toolchain).Problem is { } missing)
      Assert.Inconclusive(missing.ToString());
    if (SandboxFactory.ForHost(RunnerTesting.Toolchains).Isolation != IsolationLevel.Isolated)
      Assert.Inconclusive("the sandbox of this host cannot isolate an extractor, which catalog import runs as untrusted code");
  }

  private void Import(params string[] extra) => log.Add(Toolchain.Tooling(this.Tree, ["catalog", "import", "--family", this.Family, .. extra]));

  [Given("^the corpus file " + StepText.Quoted + " of " + StepText.Quoted + " at " + StepText.Quoted + "$")]
  public void CorpusFile(string path, string repository, string commit) {
    Requires("node");
    var folder = CorpusImporter.FilePath(_root, repository, commit, ".");
    var upstream = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
    if (!File.Exists(upstream))
      Assert.Inconclusive($"'{path}' of {repository} at {commit} is not imported; run 'polypiler-tooling corpus import --fixture cipher.checksum.adler32'");
    Copy(folder, CorpusImporter.FilePath(this.Tree, repository, commit, "."));
    this._upstream = upstream;
  }

  [Given("^the family descriptor " + StepText.Quoted + " with take \\[identity, vectors, source\\]$")]
  public void Descriptor(string file) {
    Assert.That(FamilyDescriptorLoader.Load(this.PathOf(file), file).Take, Is.EqualTo(TakeParts.Identity | TakeParts.Vectors | TakeParts.Source));
    if (file.EndsWith("demo.yaml", StringComparison.Ordinal))
      Requires("python");
    this._family = file;
  }

  [Given("^the family descriptor " + StepText.Quoted + " naming " + StepText.Quoted + " as " + StepText.Quoted + " with take \\[identity, vectors, source\\]$")]
  public void DescriptorNaming(string file, string path, string id) {
    var entry = FamilyDescriptorLoader.Load(this.PathOf(file), file).Entries.Single();
    Assert.That((entry.Path, entry.Id.Value), Is.EqualTo((path, id)));
    this.Descriptor(file);
  }

  [Given("^the family descriptor " + StepText.Quoted + " whose entry has status " + StepText.Quoted + " and a single cipher-node extractor$")]
  public void DescriptorWithStatus(string file, string status) {
    var entry = FamilyDescriptorLoader.Load(this.PathOf(file), file).Entries.Single();
    Assert.That((entry.Status.ToString().ToLowerInvariant(), entry.Vectors.Single().Extractor), Is.EqualTo((status, CipherNodeExtractor.ExtractorName)));
    this.CorpusFile(entry.Path, "Hawkynt/Hawkynt.github.io", "b3a8a8e92cbca83475986391c3cac56f0b185d29");
    this._family = file;
  }

  [Given("^" + StepText.Quoted + " already imported from family " + StepText.Quoted + "$")]
  public void AlreadyImported(string id, string family) {
    this.Descriptor($"tests/fixtures/catalog/import/{family}.yaml");
    this.Import();
    Assert.That(log.Last.ExitCode, Is.EqualTo(0), log.Last.Output);
    this._document = CatalogDocument.PathOf(Polypiler.Catalog.AlgorithmId.Parse(id)).Insert(0, "spec/");
    Assert.That(this.Document.Family, Is.EqualTo(family));
  }

  [When("^" + StepText.Quoted + " runs$")]
  public void Runs(string line) {
    var words = CommandLine.Split(line).ToArray();
    Assert.That(words[..3], Is.EqualTo(new[] { "polypiler-tooling", "catalog", "import" }));
    log.Add(Toolchain.Tooling(this.Tree, words[1..]));
  }

  [When("^the family is imported$")]
  public void Imported() => this.Import();

  [When("^the family " + StepText.Quoted + " defines the same ID with merge " + StepText.Quoted + "$")]
  public void Defines(string file, string merge) {
    Assert.That(FamilyDescriptorLoader.Load(this.PathOf(file), file).Entries.Single().Merge.ToString().ToLowerInvariant(), Is.EqualTo(merge));
    this._family = file;
    this.Import();
  }

  [Then("^" + StepText.Quoted + " lists (\\d+) vectors of origin " + StepText.Quoted + " and (\\d+) of origin " + StepText.Quoted + "$")]
  public void Lists(string document, int first, string firstOrigin, int second, string secondOrigin) {
    this._document = document;
    var origins = this.Document.Vectors.Select(vector => vector.Origin).ToList();
    Assert.That((origins.Count(origin => origin == firstOrigin), origins.Count(origin => origin == secondOrigin), origins.Count), Is.EqualTo((first, second, first + second)));
  }

  [Then("^the upstream vector with input " + StepText.Quoted + " has output " + StepText.Quoted + "$")]
  public void UpstreamVector(string input, string output)
    => Assert.That(this.Document.Vectors.Single(vector => vector.Origin == "upstream" && vector.Input == input).Output, Is.EqualTo(output));

  [Then("^the document has licence " + StepText.Quoted + ", redistribution " + StepText.Quoted + " and a source artefact$")]
  public void HasLicence(string licence, string redistribution) {
    var document = this.Document;
    Assert.That((document.Licence, document.Redistribution), Is.EqualTo((licence, redistribution)));
    Assert.That(document.Artifacts.Count(artifact => artifact.Kind == "source" && artifact.Path == document.Source.Path), Is.EqualTo(1));
  }

  [Then("^" + StepText.Quoted + " has licence " + StepText.Quoted + ", redistribution " + StepText.Quoted + " and a source artefact$")]
  public void DocumentHasLicence(string document, string licence, string redistribution) {
    Assert.That(log.Last.ExitCode, Is.EqualTo(0), log.Last.Output);
    this._document = document;
    this.HasLicence(licence, redistribution);
  }

  /// <summary>
  /// No file of the tree outside the git-ignored corpus holds a line of the upstream file of 40 characters or more
  /// (shorter lines, such as a closing brace, are no evidence of a copy).
  /// </summary>
  [Then("^no file below the repository contains a line of adler.js$")]
  public void NoLineCopied() {
    var lines = File.ReadAllLines(this._upstream ?? throw new InvalidOperationException("no corpus file was given")).Select(line => line.Trim()).Where(line => line.Length >= 40).ToHashSet(StringComparer.Ordinal);
    Assert.That(lines, Is.Not.Empty);
    var corpus = Path.Combine(this.Tree, "corpus") + Path.DirectorySeparatorChar;
    foreach (var file in Directory.EnumerateFiles(this.Tree, "*", SearchOption.AllDirectories).Where(file => !file.StartsWith(corpus, StringComparison.Ordinal)))
      Assert.That(File.ReadLines(file).Select(line => line.Trim()).Where(lines.Contains), Is.Empty, file);
  }

  [Then("^its vector with input " + StepText.Quoted + " has output " + StepText.Quoted + " of origin " + StepText.Quoted + "$")]
  public void ItsVector(string input, string output, string origin)
    => Assert.That(this.Document.Vectors.Where(vector => vector.Input == input && vector.Origin == origin).Select(vector => vector.Output), Is.EqualTo(new[] { output }));

  [Then("^a second run with --check exits 0$")]
  public void SecondCheck() {
    this.Import("--check");
    Assert.That(log.Last.ExitCode, Is.EqualTo(0), log.Last.Output);
    Assert.That(log.Last.Stdout, Does.Contain("up to date"));
  }

  [Then("^no document is written$")]
  public void NoDocument() => Assert.That(Directory.Exists(this.PathOf("spec")), Is.False);

  [Then("^the same descriptor with status " + StepText.Quoted + " is imported with exit code (\\d+)$")]
  public void SameDescriptorAs(string status, int exit) {
    var draft = "only-upstream-draft.yaml";
    File.WriteAllText(this.PathOf(draft), File.ReadAllText(this.PathOf(this.Family)).Replace("status: normative", $"status: {status}", StringComparison.Ordinal));
    this._family = draft;
    this.Import();
    Assert.That(log.Last.ExitCode, Is.EqualTo(exit), log.Last.Output);
    this._document = "spec/catalog/checksum/adler32.yaml";
    Assert.That(this.Document.Status, Is.EqualTo(status));
  }

  [Then("^with merge " + StepText.Quoted + " the document gains one entry under alternates and keeps its source$")]
  public void WithMerge(string merge) {
    var before = this.Document;
    var alternate = "collision-alternate.yaml";
    File.WriteAllText(this.PathOf(alternate), File.ReadAllText(this.PathOf(this.Family)).Replace("merge: none", $"merge: {merge}", StringComparison.Ordinal));
    this._family = alternate;
    this.Import();
    Assert.That(log.Last.ExitCode, Is.EqualTo(0), log.Last.Output);
    var after = this.Document;
    Assert.That((after.Source, after.Family, after.Alternates.Length - before.Alternates.Length), Is.EqualTo((before.Source, before.Family, 1)));
  }

}
