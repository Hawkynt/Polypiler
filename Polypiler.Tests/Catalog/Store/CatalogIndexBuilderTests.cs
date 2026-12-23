using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Tests.Catalog.Model;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Catalog.Store;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tests.Catalog.Store;

/// <summary>
/// <see cref="CatalogIndexBuilder"/> and <c>polypiler-tooling catalog build</c> (#602), on copies of the fixture trees of
/// <c>tests/fixtures/catalog/store</c>; the rows are those of the issue's test design.
/// </summary>
[TestFixture]
public sealed class CatalogIndexBuilderTests {

  private static readonly string _expected = File.ReadAllText(Path.Combine(StoreTree.Fixtures, "tree-a", "catalog", "index.json"));

  private static (int Exit, string Output, string Error) Run(StoreTree tree, params string[] args) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exit = new BuildVerb(tree.Root).Run(args, output, error);
    return (exit, output.ToString().ReplaceLineEndings("\n"), error.ToString());
  }

  private static IndexBuildResult Build(StoreTree tree)
    => new CatalogIndexBuilder(CatalogTesting.Rules).Build(SpecTree.Load(Path.Combine(tree.Root, "spec")), tree.Catalog);

  [Test]
  public void Row1_TheTreeBuildsTheHandWrittenIndex_TwiceTheSameBytes() {
    using var tree = new StoreTree();
    var expected = StoreTree.Sha256(tree.Index);
    tree.Delete("catalog/index.json");
    var first = Run(tree, "--spec", "spec/catalog", "--catalog", "catalog");
    var once = StoreTree.Sha256(tree.Index);
    var second = Run(tree, "--spec", "spec/catalog", "--catalog", "catalog");
    Assert.That((first.Exit, first.Output, first.Error), Is.EqualTo((0, "catalog/index.json: 2 entries (1 deprecated omitted)\n", "")));
    Assert.That((second.Exit, second.Output), Is.EqualTo((0, first.Output)));
    Assert.That((once, StoreTree.Sha256(tree.Index)), Is.EqualTo((expected, expected)));
    Assert.That(File.Exists(tree.Index + ".tmp"), Is.False);
  }

  [Test]
  public void Row2_TheCheckOfAnUpToDateTree_PassesAndWritesNothing() {
    using var tree = new StoreTree();
    var stamp = File.GetLastWriteTimeUtc(tree.Index);
    var run = Run(tree, "--check");
    Assert.That((run.Exit, run.Output, run.Error), Is.EqualTo((0, "catalog/index.json: 2 entries (1 deprecated omitted)\nup to date\n", "")));
    Assert.That((File.GetLastWriteTimeUtc(tree.Index), File.ReadAllText(tree.Index)), Is.EqualTo((stamp, _expected)));
  }

  [Test]
  public void Row3_WithoutTargetsFile_TargetsAreEmpty() {
    using var tree = new StoreTree();
    tree.Delete("catalog/targets.json");
    var built = Build(tree);
    Assert.That(built.Problems, Is.Empty);
    Assert.That(built.IndexJson, Does.Not.Contain("node-es2022"));
    Assert.That(built.IndexJson, Is.EqualTo(_expected.Replace(Targets, "\"targets\": []", StringComparison.Ordinal)));
  }

  // Joined with \n, not a raw literal: a Windows checkout gives the source file CRLF line ends.
  private const string Targets = "\"targets\": [\n"
    + "        {\n"
    + "          \"language\": \"javascript\",\n"
    + "          \"profile\": \"node-es2022\",\n"
    + "          \"state\": \"verified\"\n"
    + "        }\n"
    + "      ]";

  [Test]
  public void Row3_TargetsFileWithoutRowsForTheEntry_TargetsAreEmpty() {
    using var tree = new StoreTree();
    tree.Write("catalog/targets.json", """{"schemaVersion":1,"commit":"0000000000000000000000000000000000000000","targets":[{"id":"other.thing","variant":null,"language":"rust","profile":"rust-2024","sourceLanguage":"csharp","sourceProfile":"net10","state":"compiled","evidence":"x"}]}""");
    Assert.That(Build(tree).IndexJson, Is.EqualTo(_expected.Replace(Targets, "\"targets\": []", StringComparison.Ordinal)));
  }

  [Test]
  public void Row3_TargetRows_AreSortedByLanguageThenProfile_AndVariantsOfOneTargetKeepTheLowestState() {
    using var tree = new StoreTree();
    tree.Write("catalog/targets.json", """
      {"schemaVersion":1,"commit":"0000000000000000000000000000000000000000","targets":[
        {"id":"demo.arithmetic.sum32","variant":null,"language":"rust","profile":"rust-2024","sourceLanguage":"csharp","sourceProfile":"net10","state":"compiled","evidence":"a"},
        {"id":"demo.arithmetic.sum32","variant":"wrapping","language":"javascript","profile":"node-es2022","sourceLanguage":"csharp","sourceProfile":"net10","state":"executed","evidence":"b"},
        {"id":"demo.arithmetic.sum32","variant":null,"language":"javascript","profile":"node-es2022","sourceLanguage":"csharp","sourceProfile":"net10","state":"verified","evidence":"c"},
        {"id":"demo.arithmetic.sum32","variant":null,"language":"javascript","profile":"es5","sourceLanguage":"csharp","sourceProfile":"net10","state":"emitted","evidence":"d"}]}
      """);
    var built = Build(tree);
    var targets = System.Text.Json.Nodes.JsonNode.Parse(built.IndexJson!)!["entries"]![1]!["targets"]!.AsArray()
      .Select(target => $"{target!["language"]}/{target["profile"]}={target["state"]}");
    Assert.That(targets, Is.EqualTo(new[] { "javascript/es5=emitted", "javascript/node-es2022=executed", "rust/rust-2024=compiled" }));
  }

  [TestCase("not json", "is not JSON")]
  [TestCase("{\"schemaVersion\":1}", "has no 'targets' list")]
  [TestCase("[]", "has no 'targets' list")]
  [TestCase("{\"targets\":[{\"id\":\"demo.arithmetic.sum32\",\"language\":\"rust\",\"profile\":\"x\",\"state\":\"sublime\"}]}", "has a row without id, language, profile or a gate state")]
  [TestCase("{\"targets\":[1]}", "has a row without id, language, profile or a gate state")]
  [TestCase("{\"targets\":[{\"language\":\"rust\",\"profile\":\"x\",\"state\":\"compiled\"}]}", "has a row without id, language, profile or a gate state")]
  [TestCase("{\"targets\":[{\"id\":\"a.b\",\"profile\":\"x\",\"state\":\"compiled\"}]}", "has a row without id, language, profile or a gate state")]
  [TestCase("{\"targets\":[{\"id\":\"a.b\",\"language\":\"rust\",\"state\":\"compiled\"}]}", "has a row without id, language, profile or a gate state")]
  public void ABrokenTargetsFile_IsAStoreProblem(string text, string reason) {
    using var tree = new StoreTree();
    tree.Write("catalog/targets.json", text);
    var run = Run(tree);
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("PLY0902: catalogue index 'catalog/index.json' is stale or inconsistent: targets file 'targets.json' " + reason));
  }

  [Test]
  public void Row4_CrlfDocumentsAndReversedCreationOrder_GiveIdenticalBytes() {
    using var tree = new StoreTree();
    var documents = Directory.GetFiles(tree.Spec, "*.yaml", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Reverse().ToList();
    var texts = documents.Select(File.ReadAllText).ToList();
    foreach (var document in documents)
      File.Delete(document);
    foreach (var (document, text) in documents.Zip(texts))
      File.WriteAllText(document, text.ReplaceLineEndings("\r\n"));
    Assert.That(Build(tree).IndexJson, Is.EqualTo(_expected));
  }

  [Test]
  public void Row5_Stale_AnEntryMissingFromTheIndex() {
    using var tree = new StoreTree("tree-stale");
    var before = StoreTree.Sha256(tree.Index);
    var run = Run(tree, "--check");
    Assert.That((run.Exit, run.Output), Is.EqualTo((1, "")));
    Assert.That(run.Error, Does.Contain("PLY0902: catalogue index 'catalog/index.json' is stale or inconsistent: entry 'demo.arithmetic.sum32' is missing from the index"));
    Assert.That(StoreTree.Sha256(tree.Index), Is.EqualTo(before));
  }

  [Test]
  public void Row5_Stale_AnEntryWithoutDocument() {
    using var tree = new StoreTree();
    tree.Delete("spec/catalog/checksum/adler32.yaml");
    var run = Run(tree, "--check");
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("is stale or inconsistent: entry 'checksum.adler32' has no document"));
  }

  [Test]
  public void Row5_Stale_AnEntryThatDiffersFromItsDocument() {
    using var tree = new StoreTree();
    File.WriteAllText(tree.Index, _expected.Replace("\"Byte sum\"", "\"Byte total\"", StringComparison.Ordinal));
    var run = Run(tree, "--check");
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("is stale or inconsistent: entry 'demo.arithmetic.sum32' differs from its document").And.Not.Contain("checksum.adler32"));
  }

  [TestCase("crlf")]
  [TestCase("compact")]
  [TestCase("bom")]
  public void Row5_Stale_EqualEntriesInAnotherForm(string form) {
    using var tree = new StoreTree();
    File.WriteAllBytes(tree.Index, form switch {
      "crlf" => Encoding.UTF8.GetBytes(_expected.ReplaceLineEndings("\r\n")),
      "compact" => Encoding.UTF8.GetBytes(System.Text.Json.Nodes.JsonNode.Parse(_expected)!.ToJsonString()),
      _ => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(_expected)]
    });
    var run = Run(tree, "--check");
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("is stale or inconsistent: index is not in canonical form"));
  }

  [TestCase("not json at all")]
  [TestCase("[1, 2]")]
  [TestCase("{\"schemaVersion\": 1}")]
  public void Row5_Stale_AnIndexThatIsNoIndex_IsNotInCanonicalForm(string text) {
    using var tree = new StoreTree();
    File.WriteAllText(tree.Index, text);
    Assert.That(Run(tree, "--check").Error, Does.Contain("index is not in canonical form"));
  }

  [Test]
  public void Row5_Stale_NoIndexAtAll() {
    using var tree = new StoreTree();
    tree.Delete("catalog/index.json");
    var run = Run(tree, "--check");
    Assert.That((run.Exit, File.Exists(tree.Index)), Is.EqualTo((1, false)));
    Assert.That(run.Error, Does.Contain("is stale or inconsistent: index does not exist"));
  }

  [Test]
  public void Row6_ZeroDocuments_AnEmptyIndex() {
    using var tree = new StoreTree();
    tree.Delete("spec/catalog");
    Directory.CreateDirectory(tree.Spec);
    tree.Delete("catalog/vectors");
    var run = Run(tree);
    Assert.That((run.Exit, run.Output), Is.EqualTo((0, "catalog/index.json: 0 entries (0 deprecated omitted)\n")));
    Assert.That(File.ReadAllText(tree.Index), Is.EqualTo("{\n  \"schemaVersion\": 1,\n  \"entries\": []\n}\n"));
  }

  [TestCase(0, true)]
  [TestCase(1024, true)]
  [TestCase(1025, false)]
  public void Row7_InlineVectorsAreLimitedTo1024Bytes(int bytes, bool accepted) {
    using var tree = new StoreTree();
    var hex = string.Concat(Enumerable.Repeat("00", bytes));
    foreach (var key in bytes == 0 ? new[] { "input" } : ["input", "output"]) {
      var document = File.ReadAllText(tree.File("spec/catalog/demo/arithmetic/sum32.yaml"));
      tree.Write("spec/catalog/demo/arithmetic/sum32.yaml", key == "input"
        ? document.Replace("input: \"0000000100000002\"", $"input: \"{hex}\"", StringComparison.Ordinal)
        : document.Replace($"input: \"{hex}\"", "input: \"0000000100000002\"", StringComparison.Ordinal).Replace("output: \"00000003\"", $"output: \"{hex}\"", StringComparison.Ordinal));
      var built = Build(tree);
      Assert.That(built.IndexJson is not null, Is.EqualTo(accepted), key);
      if (!accepted)
        Assert.That(built.Problems.Single(), Is.EqualTo(new Polypiler.Catalog.CatalogProblem(CatalogIndexBuilder.StoreRule, "vector of 1025 bytes must be a vector set", "demo.arithmetic.sum32")));
    }
  }

  [Test]
  public void Row7_TheBigTree_FailsWithTheEntryNamed() {
    using var tree = new StoreTree("tree-big");
    var before = File.ReadAllText(tree.Index);
    var run = Run(tree);
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("PLY0902: catalogue index 'catalog/index.json' is stale or inconsistent: entry 'demo.arithmetic.sum32': vector of 1025 bytes must be a vector set"));
    Assert.That(File.ReadAllText(tree.Index), Is.EqualTo(before));
  }

  [Test]
  public void Row8_EveryDocumentDeprecated_AnEmptyIndex() {
    using var tree = new StoreTree();
    foreach (var document in Directory.GetFiles(tree.Spec, "*.yaml", SearchOption.AllDirectories)) {
      var text = File.ReadAllText(document);
      if (!text.Contains("status: deprecated", StringComparison.Ordinal))
        File.WriteAllText(document, text.Replace("status: draft", "status: deprecated\ndeprecatedIn: P3", StringComparison.Ordinal).Replace("normative: \"\"", "normative: \"The entry MUST NOT be offered.\"", StringComparison.Ordinal));
    }

    tree.Delete("catalog/vectors");
    var run = Run(tree);
    Assert.That((run.Exit, run.Output), Is.EqualTo((0, "catalog/index.json: 0 entries (3 deprecated omitted)\n")));
  }

  [Test]
  public void Row9_AnInvalidSpecTree_BuildsNothing() {
    using var tree = new StoreTree();
    tree.Delete("catalog/index.json");
    var document = File.ReadAllText(tree.File("spec/catalog/demo/arithmetic/sum32.yaml"));
    tree.Write("spec/catalog/demo/arithmetic/sum32.yaml", document.Replace("determinism: deterministic", "determinism: sometimes", StringComparison.Ordinal));
    var run = Run(tree);
    Assert.That((run.Exit, File.Exists(tree.Index)), Is.EqualTo((1, false)));
    Assert.That(run.Error, Does.Contain("PLY0040").And.Contain("PLY0902: catalogue index 'catalog/index.json' is stale or inconsistent: spec tree is invalid"));
  }

  [Test]
  public void Row10_AnOrphanVectorFile_IsRefusedAndNothingIsWritten() {
    using var tree = new StoreTree("tree-orphan");
    tree.Delete("catalog/index.json");
    var run = Run(tree);
    Assert.That((run.Exit, File.Exists(tree.Index)), Is.EqualTo((1, false)));
    Assert.That(run.Error, Does.Contain("vector file 'vectors/demo.nothing.vectors.json' is referenced by no entry"));
  }

  [Test]
  public void Row10_AReferencedVectorFileThatIsAbsent_IsRefused() {
    using var tree = new StoreTree();
    tree.Delete("catalog/vectors");
    var run = Run(tree);
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("vector file 'vectors/demo.arithmetic.sum32.vectors.json' does not exist"));
  }

  [Test]
  public void Row11_AnIndexThatBreaksAModelRule_IsReportedAsPly0900() {
    using var tree = new StoreTree();
    var before = File.ReadAllText(tree.Index);
    var adler = File.ReadAllText(tree.File("spec/catalog/checksum/adler32.yaml"));
    tree.Write("spec/catalog/checksum/adler32.yaml", adler.Replace("  algorithm: checksum.adler32\n", "  algorithm: checksum.adler32\n  aliases: [bytesum]\n", StringComparison.Ordinal));
    var run = Run(tree);
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("PLY0900: catalogue entry 'checksum.adler32' violates rule 'alias-collision'"));
    Assert.That(File.ReadAllText(tree.Index), Is.EqualTo(before));
  }

  [Test]
  public void Row12_AnUnwritableCatalogue_KeepsThePreviousIndex() {
    if (OperatingSystem.IsWindows()) {
      Assert.Ignore("a read-only directory is a POSIX permission");
    } else {
      using var tree = new StoreTree();
      File.WriteAllText(tree.Index, "previous");
      File.SetUnixFileMode(tree.Catalog, UnixFileMode.UserRead | UnixFileMode.UserExecute);
      var run = Run(tree);
      File.SetUnixFileMode(tree.Catalog, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
      Assert.That(run.Exit, Is.EqualTo(1));
      Assert.That(run.Error, Does.Contain("PLY0005: cannot write 'catalog/index.json'"));
      Assert.That(File.ReadAllText(tree.Index), Is.EqualTo("previous"));
    }
  }

  [Test]
  public void AnUnwritableIndexFile_IsReportedAndTheTemporaryFileRemoved() {
    using var tree = new StoreTree();
    tree.Delete("catalog/index.json");
    Directory.CreateDirectory(tree.Index);
    var run = Run(tree);
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("PLY0005: cannot write 'catalog/index.json'"));
    Assert.That(File.Exists(tree.Index + ".tmp"), Is.False);
  }

  [TestCase(new[] { "--bogus" }, "unknown option '--bogus'")]
  [TestCase(new[] { "--spec" }, "option '--spec' requires a value")]
  [TestCase(new[] { "--catalog", "a", "--catalog", "b" }, "option '--catalog' is given more than once")]
  [TestCase(new[] { "--spec", "a", "--spec", "b" }, "option '--spec' is given more than once")]
  [TestCase(new[] { "--spec", "spec/languages" }, "'--spec spec/languages' must name the folder 'catalog' of a spec root")]
  public void UsageErrors_Exit2(string[] args, string message) {
    using var tree = new StoreTree();
    var run = Run(tree, args);
    Assert.That(run.Exit, Is.EqualTo(2));
    Assert.That(run.Error, Does.Contain("PLY0003: " + message));
  }

  [Test]
  public void AMissingSpecDirectory_IsPly0004() {
    using var tree = new StoreTree();
    var run = Run(tree, "--spec", "nowhere/catalog");
    Assert.That((run.Exit, run.Error), Is.EqualTo((1, "polypiler-tooling: error PLY0004: spec directory 'nowhere/catalog' does not exist" + Environment.NewLine)));
  }

  [Test]
  public void ABrokenLicencePolicy_IsReported() {
    using var tree = new StoreTree();
    tree.Write("tooling/licensing/policy.yaml", "not: [a policy");
    var run = Run(tree);
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("error PLY"));
  }

  [Test]
  public void WithoutAPolicyAboveTheCatalogue_ThePolicyOfTheCurrentDirectoryIsUsed() {
    using var tree = new StoreTree();
    var elsewhere = Directory.CreateTempSubdirectory("polypiler-catalog-elsewhere-").FullName;
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      var exit = new BuildVerb(tree.Root).Run(["--catalog", Path.Combine(elsewhere, "catalog"), "--check"], output, error);
      Assert.That(exit, Is.EqualTo(1));
      Assert.That(error.ToString(), Does.Contain("vector file 'vectors/demo.arithmetic.sum32.vectors.json' does not exist"));
    } finally {
      Directory.Delete(elsewhere, true);
    }
  }

  [Test]
  public void Arguments_AreChecked() {
    var builder = new CatalogIndexBuilder(CatalogTesting.Rules);
    Assert.That(() => new CatalogIndexBuilder(null!), Throws.ArgumentNullException);
    Assert.That(() => builder.Build(null!, "x"), Throws.ArgumentNullException);
    Assert.That(() => builder.Build(SpecTree.Load(Path.Combine(StoreTree.Fixtures, "tree-a", "spec")), null!), Throws.ArgumentNullException);
    Assert.That(() => CatalogIndexBuilder.Compare(null!, []), Throws.ArgumentNullException);
    Assert.That(() => new BuildVerb().Run(null!, TextWriter.Null, TextWriter.Null), Throws.ArgumentNullException);
    Assert.That(() => new BuildVerb().Run([], null!, TextWriter.Null), Throws.ArgumentNullException);
    Assert.That(() => new BuildVerb().Run([], TextWriter.Null, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void TheRepositoryIndex_IsUpToDate() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exit = new BuildVerb(Polypiler.Prototype.Testing.PrototypeFixture.RepositoryRoot).Run(["--check"], output, error);
    Assert.That(exit, Is.EqualTo(0), error.ToString());
  }

}
