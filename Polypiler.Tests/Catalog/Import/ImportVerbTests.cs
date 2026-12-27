using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Catalog.Import;
using Polypiler.Core;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;
using Polypiler.Tooling.Toolchains;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Tests.Catalog.Import;

/// <summary>
/// <c>polypiler-tooling catalog import</c> (#600), <see cref="CorpusSourceFiles"/> and the descriptor schema, on a
/// temporary tree that holds the repository's licence policy, corpus manifest and import fixtures.
/// </summary>
[TestFixture]
public sealed class ImportVerbTests {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;
  private const string Fixtures = "tests/fixtures/catalog/import";

  /// <summary>The pin of the Cipher repository in the corpus manifest, which moves on its own.</summary>
  private static readonly string _pin = CorpusManifest.Load(Path.Combine(_root, "tooling", "corpus", "corpus.yaml")).Repository("Hawkynt/Hawkynt.github.io")!.Commit;

  private static void Copy(string from, string to) {
    foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) {
      var target = Path.Combine(to, Path.GetRelativePath(from, file));
      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Copy(file, target);
    }
  }

  /// <summary>A tree with the policy, the texts, the corpus manifest and the import fixtures; nothing of the corpus is imported.</summary>
  private static TempTree Tree() {
    var tree = new TempTree();
    Copy(Path.Combine(_root, "tooling", "licensing"), tree.PathOf("tooling/licensing"));
    Copy(Path.Combine(_root, "tests", "fixtures", "catalog", "import"), tree.PathOf(Fixtures));
    tree.Write(CorpusManifest.RepositoryPath, File.ReadAllText(Path.Combine(_root, "tooling", "corpus", "corpus.yaml")));
    return tree;
  }

  private static (int Code, string Output, string Error) Run(TempTree tree, Func<string, IExtractorRunner> runners, params string[] args) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var code = new ImportVerb(tree.Root, runners, _ => "unknown").Run(args, output, error);
    return (code, output.ToString(), error.ToString());
  }

  private static (int Code, string Output, string Error) Run(TempTree tree, params string[] args) => Run(tree, _ => FakeRunner.Computing(Fletcher), args);

  /// <summary>Fletcher-16 of the input hex, as the reference implementation prints it.</summary>
  private static string Fletcher(string hex) {
    int low = 0, high = 0;
    foreach (var value in System.Convert.FromHexString(hex)) {
      low = (low + value) % 255;
      high = (high + low) % 255;
    }

    return ((high << 8) | low).ToString("X4", System.Globalization.CultureInfo.InvariantCulture);
  }

  [TestCase(new string[0], "catalog import needs '--family <file>'")]
  [TestCase(new[] { "--nope" }, "unknown option '--nope'")]
  [TestCase(new[] { "--family" }, "option '--family' requires a value")]
  [TestCase(new[] { "--family", "a", "--family", "b" }, "option '--family' is given more than once")]
  public void UsageErrors_Exit2(string[] args, string message) {
    using var tree = new TempTree();
    var (code, _, error) = Run(tree, args);
    Assert.That((code, error.Trim()), Is.EqualTo((2, $"polypiler-tooling: error PLY0003: {message}")));
  }

  [Test]
  public void TheDemoFamily_IsImported_AndASecondCheckPasses() {
    using var tree = Tree();
    var (code, output, error) = Run(tree, "--family", $"{Fixtures}/demo.yaml");
    Assert.That((code, error), Is.EqualTo((0, "")));
    Assert.That(output, Is.EqualTo("wrote spec/catalog/demo/checksum/fletcher16.yaml\nwrote artifacts/catalog/import/demo.log.json\nfamily 'demo': 1 of 1 entry imported\n".Replace("\n", Environment.NewLine, StringComparison.Ordinal)));
    var document = CatalogDocument.Parse(tree.Read("spec/catalog/demo/checksum/fletcher16.yaml"));
    Assert.That((document.Licence, document.Redistribution, document.Source.Commit), Is.EqualTo(("LGPL-3.0-or-later", "notice-required", CorpusSourceFiles.Uncommitted)));
    Assert.That(document.Artifacts.Select(artifact => (artifact.Kind, artifact.Path)), Is.EqualTo(new[] { ("notice", $"{Fixtures}/src/fletcher16.cs"), ("source", $"{Fixtures}/src/fletcher16.cs") }));
    Assert.That(document.Vectors.Select(vector => (vector.Input, vector.Output, vector.Origin)), Is.EqualTo(new[] { ("6162636465", "C8F0", "published"), ("6162636465", "C8F0", "independent"), ("", "0000", "independent"), ("61", "6161", "independent") }));

    var check = Run(tree, "--family", $"{Fixtures}/demo.yaml", "--check");
    Assert.That((check.Code, check.Error, check.Output.Trim()), Is.EqualTo((0, "", "family 'demo': 1 of 1 entry imported, up to date")));
  }

  [Test]
  public void Check_ReportsAChangedAndAMissingDocument() {
    using var tree = Tree();
    Run(tree, "--family", $"{Fixtures}/demo.yaml");
    tree.Write("spec/catalog/demo/checksum/fletcher16.yaml", tree.Read("spec/catalog/demo/checksum/fletcher16.yaml").Replace("Fletcher-16 checksum", "edited", StringComparison.Ordinal));
    var (code, output, error) = Run(tree, "--family", $"{Fixtures}/demo.yaml", "--check");
    Assert.That((code, error.Trim()), Is.EqualTo((1, "polypiler-tooling: error PLY0091: generated document out of date: 'spec/catalog/demo/checksum/fletcher16.yaml' differs")));
    Assert.That(output.Trim(), Is.EqualTo("family 'demo': 1 of 1 entry imported, 1 file out of date"));

    File.Delete(tree.PathOf("spec/catalog/demo/checksum/fletcher16.yaml"));
    Assert.That(Run(tree, "--family", $"{Fixtures}/demo.yaml", "--check").Error, Does.Contain("' is missing"));
    Assert.That(tree.Exists("spec/catalog/demo/checksum/fletcher16.yaml"), Is.False);
  }

  [Test]
  public void Check_KeepsTheExitCodeOfARefusal() {
    using var tree = Tree();
    var (code, output, _) = Run(tree, "--family", $"{Fixtures}/take-source-reference-only.yaml", "--check");
    Assert.That((code, output.Trim()), Is.EqualTo((8, "family 'demo-reference': 0 of 1 entry imported, up to date")));
  }

  [Test]
  public void Check_CountsEntriesAndFiles_InThePlural() {
    using var tree = Tree();
    // A checkout with CRLF line ends (Windows) is read with LF ones, as the splits below expect.
    var family = tree.Read($"{Fixtures}/take-source-reference-only.yaml").ReplaceLineEndings("\n");
    var entry = family.Split("entries:\n")[1];
    tree.Write("two.yaml", family.Replace("take: [identity, vectors, source]", "take: [identity, vectors]", StringComparison.Ordinal) + entry.Replace("demo.reference.sample", "demo.reference.other", StringComparison.Ordinal));
    var (code, output, _) = Run(tree, "--family", "two.yaml", "--check");
    Assert.That((code, output.Trim()), Is.EqualTo((1, "family 'demo-reference': 2 of 2 entries imported, 2 files out of date")));
  }

  [Test]
  public void TakingSourceFromAReferenceOnlyFile_Exits8() {
    using var tree = Tree();
    var (code, _, error) = Run(tree, "--family", $"{Fixtures}/take-source-reference-only.yaml");
    Assert.That((code, error.Trim()), Is.EqualTo((8, $"polypiler: error PLY0904: 'demo.reference.sample': '{Fixtures}/src/reference_only.c' is reference-only under licence 'GPL-2.0-only'; taking 'source' is not permitted")));
    Assert.That(Directory.Exists(tree.PathOf("spec")), Is.False);
  }

  [Test]
  public void TheCollisionFamily_IsRefused_AndMayAddAnAlternate() {
    using var tree = Tree();
    Run(tree, "--family", $"{Fixtures}/demo.yaml");
    var (code, _, error) = Run(tree, "--family", $"{Fixtures}/collision.yaml");
    Assert.That((code, error.Trim()), Is.EqualTo((1, $"polypiler: error PLY0905: 'demo.checksum.fletcher16' is already defined by family 'demo' ({Fixtures}/demo.yaml)")));
    tree.Write("alternate.yaml", tree.Read($"{Fixtures}/collision.yaml").Replace("merge: none", "merge: alternate", StringComparison.Ordinal));
    Assert.That(Run(tree, "--family", "alternate.yaml").Code, Is.EqualTo(0));
    var document = CatalogDocument.Parse(tree.Read("spec/catalog/demo/checksum/fletcher16.yaml"));
    Assert.That((document.Source.Path, document.Alternates.Single().Path, document.Alternates.Single().Language), Is.EqualTo(($"{Fixtures}/src/fletcher16.cs", $"{Fixtures}/fletcher16_ref.py", "python")));
  }

  [Test]
  public void AMissingCorpusFile_IsPLY0025() {
    using var tree = Tree();
    var (code, _, error) = Run(tree, "--family", $"{Fixtures}/cipher-adler.yaml");
    Assert.That((code, error.Trim()), Is.EqualTo((1, $"polypiler: error PLY0025: 'Cipher/algorithms/checksum/adler.js' does not exist in Hawkynt/Hawkynt.github.io at {_pin}: it is not imported; run 'polypiler-tooling corpus import'")));
  }

  [Test]
  public void AMalformedDescriptor_IsPLY0040() {
    using var tree = Tree();
    tree.Write("bad.yaml", "schema: 2\n");
    var (code, _, error) = Run(tree, "--family", "bad.yaml");
    Assert.That((code, error.Trim()), Is.EqualTo((1, "polypiler: error PLY0040: bad.yaml#/schema: expected 1")));
  }

  [Test]
  public void AnUnreadableDescriptor_IsNamed() {
    using var tree = Tree();
    var (code, _, error) = Run(tree, "--family", "missing.yaml");
    Assert.That(code, Is.EqualTo(1));
    Assert.That(error, Does.StartWith("polypiler-tooling: error PLY0004: family descriptor 'missing.yaml' cannot be read: "));
  }

  [Test]
  public void AMissingPolicy_IsReported() {
    using var tree = new TempTree();
    tree.Write("d.yaml", File.ReadAllText(Path.Combine(_root, "tests", "fixtures", "catalog", "import", "demo.yaml")));
    var (code, _, error) = Run(tree, "--family", "d.yaml");
    Assert.That(code, Is.EqualTo(1));
    Assert.That(error, Does.Contain("cannot read"));
  }

  [Test]
  public void AMalformedProtocolRegistry_IsPLY0040() {
    using var tree = Tree();
    tree.Write(ProtocolRegistry.FilePath, "protocols: x\n");
    var (code, _, error) = Run(tree, "--family", $"{Fixtures}/demo.yaml");
    Assert.That((code, error.Trim()), Is.EqualTo((1, "polypiler-tooling: error PLY0040: tooling/catalog/protocols.yaml: expected 'protocols' as a list of {name, description}")));
  }

  [Test]
  public void ARunnerThatCannotBeCreated_FailsTheExtraction_ButNotAPublishedFamily() {
    using var tree = Tree();
    var created = 0;
    Func<string, IExtractorRunner> broken = _ => {
      ++created;
      throw new ToolchainLockException([]);
    };
    var (code, _, error) = Run(tree, broken, "--family", $"{Fixtures}/demo.yaml");
    Assert.That((code, created), Is.EqualTo((1, 1)));
    Assert.That(error, Does.Contain("PLY0903: import of 'demo.checksum.fletcher16' failed: extractor 'reference-run' could not run"));

    tree.Write("published.yaml", tree.Read($"{Fixtures}/take-source-reference-only.yaml").Replace("take: [identity, vectors, source]", "take: [identity, vectors]", StringComparison.Ordinal));
    Assert.That((Run(tree, broken, "--family", "published.yaml").Code, created), Is.EqualTo((0, 1)));
  }

  [Test]
  public void TheSandboxedRunner_NeedsTheLock() {
    using var tree = new TempTree();
    Assert.Throws<ToolchainLockException>(() => ImportVerb.SandboxedRunner(tree.Root));
    Assert.That(ImportVerb.SandboxedRunner(_root), Is.InstanceOf<SandboxedExtractorRunner>());
  }

  private sealed class Resolver : IToolchainResolver {

    public ToolchainResolution Resolve(string toolchain)
      => toolchain == "node" ? ToolchainResolution.Found("/usr/bin/node", ["/opt/node"]) : ToolchainResolution.Failed(new Diagnostic("PLY0100", DiagnosticSeverity.Error, "missing"));

  }

  [Test]
  public void EveryToolchain_SeesTheTree() {
    var resolver = new ImportVerb.ShowingTree(new Resolver(), "/tree");
    Assert.That(resolver.Resolve("node").Roots, Is.EqualTo(new[] { "/opt/node", "/tree" }));
    Assert.That(resolver.Resolve("python").Problem!.Message, Is.EqualTo("missing"));
  }

  [Test]
  public void TheCatalogCommand_DispatchesImport() {
    using var tree = new TempTree();
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(new CatalogCommand(tree.Root).Run(["import"], output, error), Is.EqualTo(2));
    Assert.That(error.ToString(), Does.Contain("catalog import needs '--family <file>'"));
    Assert.That(new ImportVerb(), Is.Not.Null);
  }

  // CorpusSourceFiles

  private static CorpusSourceFiles Sources(TempTree tree, string commit = "unknown", string? manifest = null) {
    var policy = LicencePolicy.Load(Path.Combine(_root, "tooling", "licensing", "policy.yaml"));
    var texts = LicenceTexts.Load(Path.Combine(_root, "tooling", "licensing", "texts"));
    var corpus = CorpusManifest.Parse(manifest ?? File.ReadAllText(Path.Combine(_root, "tooling", "corpus", "corpus.yaml")), "corpus.yaml");
    return new(tree.Root, corpus, new LicenceDetector(policy, texts), _ => commit);
  }

  [TestCase("0123456789abcdef0123456789abcdef01234567", "0123456789abcdef0123456789abcdef01234567")]
  [TestCase("0123456789ABCDEF0123456789ABCDEF01234567", CorpusSourceFiles.Uncommitted)]
  [TestCase("unknown", CorpusSourceFiles.Uncommitted)]
  public void TheOwnRepository_IsTheTree_AtItsCommit(string commit, string pin) {
    using var tree = Tree();
    var location = Sources(tree, commit).Locate("hawkynt/polypiler", $"{Fixtures}/src/fletcher16.cs");
    Assert.That((location.File, location.Commit, location.Problem, location.Notice), Is.EqualTo((tree.PathOf($"{Fixtures}/src/fletcher16.cs"), pin, (Diagnostic?)null, $"{Fixtures}/src/fletcher16.cs")));
  }

  [Test]
  public void AFileWithoutHeader_NamesItsNearestLicenceFile_OrItself() {
    using var tree = Tree();
    tree.Write("pkg/LICENSE", "text");
    tree.Write("pkg/sub/a.txt", "no header");
    tree.Write("b.txt", "no header");
    Assert.That(Sources(tree).Locate(CorpusSourceFiles.OwnRepository, "pkg/sub/a.txt").Notice, Is.EqualTo("pkg/LICENSE"));
    Assert.That(Sources(tree).Locate(CorpusSourceFiles.OwnRepository, "b.txt").Notice, Is.EqualTo("b.txt"));
  }

  [TestCase("missing.cs", "'missing.cs' does not exist in Hawkynt/Polypiler at 0000000000000000000000000000000000000000: no such file in the tree")]
  [TestCase("../x.cs", "'../x.cs' does not exist in Hawkynt/Polypiler at 0000000000000000000000000000000000000000: ")]
  public void AnOwnFileThatIsNotThere_IsPLY0025(string path, string message) {
    using var tree = Tree();
    var location = Sources(tree).Locate(CorpusSourceFiles.OwnRepository, path);
    Assert.That((location.File, location.Problem!.Code), Is.EqualTo(((string?)null, "PLY0025")));
    Assert.That(location.Problem.Message, Does.StartWith(message));
  }

  [Test]
  public void ARepositoryOutsideTheCorpus_IsPLY0025() {
    using var tree = Tree();
    Assert.That(Sources(tree).Locate("o/r", "a.c").Problem!.Message, Is.EqualTo("'a.c' does not exist in o/r: the repository is not listed in tooling/corpus/corpus.yaml"));
  }

  [Test]
  public void AnImportedCorpusFile_IsFoundAtThePin_WithItsLicence() {
    using var tree = Tree();
    tree.Write($"corpus/upstream/Hawkynt/Hawkynt.github.io@{_pin}/Cipher/LICENSE", File.ReadAllText(Path.Combine(_root, "LICENSE")));
    tree.Write($"corpus/upstream/Hawkynt/Hawkynt.github.io@{_pin}/Cipher/algorithms/checksum/adler.js", "// adler\n");
    var sources = Sources(tree);
    var location = sources.Locate("Hawkynt/Hawkynt.github.io", "Cipher/algorithms/checksum/adler.js");
    Assert.That((location.Commit, location.Notice, location.Problem), Is.EqualTo((_pin, "Cipher/LICENSE", (Diagnostic?)null)));
    Assert.That(sources.Licence("Hawkynt/Hawkynt.github.io", "Cipher/algorithms/checksum/adler.js"), Is.EqualTo(new SourceLicence("LGPL-3.0-or-later", null)));
  }

  [Test]
  public void Licences_OfOwnFiles_ComeFromTheirHeaders() {
    using var tree = Tree();
    tree.Write("plain.txt", "no licence anywhere");
    var sources = Sources(tree);
    Assert.That(sources.Licence(CorpusSourceFiles.OwnRepository, $"{Fixtures}/src/reference_only.c"), Is.EqualTo(new SourceLicence("GPL-2.0-only", null)));
    Assert.That(sources.Licence(CorpusSourceFiles.OwnRepository, $"{Fixtures}/src/gpl_sample.c"), Is.EqualTo(new SourceLicence("GPL-3.0-only", null)));
    Assert.That(sources.Licence(CorpusSourceFiles.OwnRepository, "plain.txt"), Is.EqualTo(new SourceLicence(null, "no licence was found")));
    Assert.That(sources.Licence(CorpusSourceFiles.OwnRepository, "gone.txt").Undetermined, Does.Contain("no such file in the tree"));
  }

  [Test]
  public void ALicenceFileThatDisagreesWithTheDeclaredLicence_IsUndetermined() {
    using var tree = Tree();
    var file = Path.Combine(_root, "tooling", "corpus", "corpus.yaml");
    var pinned = CorpusManifest.Load(file).Repository("Hawkynt/PB-Compiler")!;
    var declared = $"commit: {pinned.Commit}\n    licence: ";
    var manifest = File.ReadAllText(file).ReplaceLineEndings("\n").Replace(declared + pinned.Licence, declared + "MIT", StringComparison.Ordinal);
    tree.Write($"corpus/upstream/{pinned.Folder}/LICENSE", File.ReadAllText(Path.Combine(_root, "LICENSE")));
    tree.Write($"corpus/upstream/{pinned.Folder}/a.bas", "PRINT 1\n");
    Assert.That(Sources(tree, manifest: manifest).Licence("Hawkynt/PB-Compiler", "a.bas").Undetermined, Does.Contain("disagrees"));
  }

  [Test]
  public void NullArguments_Throw() {
    using var tree = Tree();
    var sources = Sources(tree);
    Assert.Throws<ArgumentNullException>(() => sources.Locate(null!, "a"));
    Assert.Throws<ArgumentNullException>(() => sources.Locate("a/b", null!));
    Assert.Throws<ArgumentNullException>(() => sources.Licence(null!, "a"));
    Assert.Throws<ArgumentNullException>(() => sources.Licence("a/b", null!));
  }

  // The schema, checked by JsonSchema.Net, which shares no code with the loader.

  private static readonly JsonSchema _schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(_root, "spec", "schemas", "catalog-family.schema.json")));

  private static JsonElement ToJson(string yaml) {
    var stream = new YamlStream();
    stream.Load(new StringReader(yaml));
    return JsonSerializer.SerializeToElement(ToNode(stream.Documents[0].RootNode));
  }

  private static System.Text.Json.Nodes.JsonNode? ToNode(YamlNode node) => node switch {
    YamlMappingNode mapping => new System.Text.Json.Nodes.JsonObject(mapping.Children.Select(pair => new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(((YamlScalarNode)pair.Key).Value!, ToNode(pair.Value)))),
    YamlSequenceNode sequence => new System.Text.Json.Nodes.JsonArray([.. sequence.Children.Select(ToNode)]),
    YamlScalarNode { Style: YamlDotNet.Core.ScalarStyle.Plain } plain when int.TryParse(plain.Value, out var number) => System.Text.Json.Nodes.JsonValue.Create(number),
    YamlScalarNode scalar => System.Text.Json.Nodes.JsonValue.Create(scalar.Value),
    _ => null
  };

  [Test]
  public void TheSchema_IsValidAgainstTheMetaSchema() {
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "spec", "schemas", "catalog-family.schema.json")));
    Assert.That(MetaSchemas.Draft202012.Evaluate(document.RootElement).IsValid, Is.True);
  }

  [TestCase("tests/fixtures/catalog/import/demo.yaml")]
  [TestCase("tests/fixtures/catalog/import/cipher-adler.yaml")]
  [TestCase("tests/fixtures/catalog/import/only-upstream.yaml")]
  [TestCase("tests/fixtures/catalog/import/take-source-reference-only.yaml")]
  [TestCase("tests/fixtures/catalog/import/collision.yaml")]
  [TestCase("tests/fixtures/catalog/import/no-tests.yaml")]
  [TestCase("tooling/catalog/families/demo.yaml")]
  public void EveryDescriptor_ConformsToTheSchema(string path)
    => Assert.That(_schema.Evaluate(ToJson(File.ReadAllText(Path.Combine(_root, path)))).IsValid, Is.True);

  [TestCase("take: [identity, vectors, source]", "take: [vectors]")]
  [TestCase("family: demo", "family: Demo")]
  [TestCase("exactness: bit-exact", "exactness: close")]
  [TestCase("implementation: independent", "implementation: mine")]
  [TestCase("toolchain: python", "algorithm: x")]
  [TestCase("output: \"C8F0\"", "output: \"C8F\"")]
  public void AMalformedDescriptor_IsRefusedBySchemaAndLoaderAlike(string from, string to) {
    var text = File.ReadAllText(Path.Combine(_root, "tests", "fixtures", "catalog", "import", "demo.yaml")).Replace(from, to, StringComparison.Ordinal);
    Assert.That(_schema.Evaluate(ToJson(text)).IsValid, Is.False);
    Assert.Throws<FamilyDescriptorException>(() => FamilyDescriptorLoader.Parse(text, "demo.yaml"));
  }

}
