using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog.Import;
using Polypiler.Core;
using Polypiler.Core.Verification.Oracles;

namespace Polypiler.Tests.Catalog.Import;

/// <summary>
/// <see cref="FamilyImporter"/> (#600): the take table, the extractors' agreement, the status rule, the inline limit,
/// merging with another family's document, the check mode and the log, on a temporary tree with fake sources and
/// processes.
/// </summary>
[TestFixture]
public sealed class FamilyImporterTests {

  private const string Document = "spec/catalog/demo/checksum/fletcher16.yaml";

  private static ImportResult Import(TempTree tree, string entries, FakeSources? sources = null, FakeRunner? runner = null, string header = ImportTesting.Header, bool check = false)
    => new FamilyImporter().Import(ImportTesting.Descriptor(entries, header), ImportTesting.Options(tree, sources ?? new FakeSources(tree.Root), runner ?? FakeRunner.Printing()) with { Check = check });

  private static CatalogDocument Written(TempTree tree, string path = Document) => CatalogDocument.Parse(tree.Read(path));

  [Test]
  public void PublishedAndReference_WriteTheDocumentWithItsSourceAndNotice() {
    using var tree = new TempTree();
    var runner = FakeRunner.Computing(_ => "C8F0");
    var result = Import(tree, ImportTesting.Entry(vectors: ImportTesting.Published + "\n" + ImportTesting.Reference), runner: runner);
    Assert.That((result.ExitCode, result.Diagnostics), Is.EqualTo((ExitCode.Success, Array.Empty<Diagnostic>())));
    Assert.That(result.Changed, Is.EqualTo(new[] { Document, "artifacts/catalog/import/demo.log.json" }));

    var document = Written(tree);
    Assert.That(document.Family, Is.EqualTo("demo"));
    Assert.That(document.Descriptor, Is.EqualTo("tests/demo.yaml"));
    Assert.That((document.Licence, document.Redistribution, document.Status), Is.EqualTo(("LGPL-3.0-or-later", "notice-required", "draft")));
    Assert.That(document.Artifacts, Is.EqualTo(new[] { new DocumentArtifact("notice", "LICENSE"), new DocumentArtifact("source", "src/fletcher16.cs") }));
    Assert.That(document.Vectors.Select(vector => (vector.Origin, vector.Output)), Is.EqualTo(new[] { ("published", "C8F0"), ("independent", "C8F0") }));
    Assert.That(document.Source, Is.EqualTo(new DocumentSource("Hawkynt/Polypiler", "b3a8a8e92cbca83475986391c3cac56f0b185d29", "src/fletcher16.cs", "csharp", null, null)));
    Assert.That(document.Owner, Is.EqualTo("Hawkynt"));

    Assert.That(runner.Runs.Single().Arguments, Is.EqualTo(new[] { tree.Root + "/ref.py", "6162636465" }));
    Assert.That(runner.Runs.Single().Timeout, Is.EqualTo(TimeSpan.FromSeconds(60)));
    Assert.That(result.Log.Single(), Is.EqualTo(new ImportLogRecord("demo.checksum.fletcher16", "draft", 0, 1, 1, "reproduced", "1 input reproduced")));
    Assert.That(tree.Read("artifacts/catalog/import/demo.log.json"), Does.Contain("\"agreement\": \"reproduced\"").And.Contain("\"independent\": 1"));
  }

  [Test]
  public void ASecondRun_ChangesNoByte_AndCheckPasses() {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry());
    var before = tree.Read(Document);
    var again = Import(tree, ImportTesting.Entry());
    Assert.That((again.Changed, tree.Read(Document)), Is.EqualTo((Array.Empty<string>(), before)));
    var check = Import(tree, ImportTesting.Entry(), check: true);
    Assert.That((check.Changed, check.Files), Is.EqualTo((Array.Empty<string>(), new[] { Document })));
  }

  [Test]
  public void Check_WritesNothing_AndNamesWhatWouldChange() {
    using var tree = new TempTree();
    var result = Import(tree, ImportTesting.Entry(), check: true);
    Assert.That(result.Changed, Is.EqualTo(new[] { Document }));
    Assert.That(Directory.EnumerateFileSystemEntries(tree.Root), Is.Empty);

    Import(tree, ImportTesting.Entry());
    tree.Write(Document, tree.Read(Document).Replace("Fletcher-16 checksum", "edited", StringComparison.Ordinal));
    Assert.That(Import(tree, ImportTesting.Entry(), check: true).Changed, Is.EqualTo(new[] { Document }));
  }

  [Test]
  public void ZeroEntries_WriteOnlyTheLog() {
    using var tree = new TempTree();
    var result = Import(tree, "[]".Insert(0, " "), header: ImportTesting.Header);
    Assert.That((result.ExitCode, result.Changed), Is.EqualTo((ExitCode.Success, new[] { "artifacts/catalog/import/demo.log.json" })));
    Assert.That(tree.Read("artifacts/catalog/import/demo.log.json"), Is.EqualTo("[]\n"));
  }

  [Test]
  public void OneFailingEntryAmongThree_TheOthersAreWritten() {
    using var tree = new TempTree();
    var sources = new FakeSources(tree.Root);
    sources.Missing.Add("src/missing.cs");
    var result = Import(tree, string.Join("\n", ImportTesting.Entry("demo.a.one"), ImportTesting.Entry("demo.a.two", "src/missing.cs"), ImportTesting.Entry("demo.a.three")), sources);
    Assert.That((result.ExitCode, result.Diagnostics.Single().Code), Is.EqualTo((ExitCode.EnvironmentError, "PLY0025")));
    Assert.That((tree.Exists("spec/catalog/demo/a/one.yaml"), tree.Exists("spec/catalog/demo/a/two.yaml"), tree.Exists("spec/catalog/demo/a/three.yaml")), Is.EqualTo((true, false, true)));
    Assert.That(result.Log.Select(record => record.Status), Is.EqualTo(new[] { "draft", "refused", "draft" }));
    Assert.That(result.Log[1].Detail, Does.StartWith("PLY0025: 'src/missing.cs' does not exist"));
  }

  [TestCase(null, "undetermined", "NOASSERTION")]
  [TestCase("PROPRIETARY", "denied", "PROPRIETARY")]
  [TestCase("(", "denied", "(")]
  public void ADeniedOrUndeterminedFile_IsRefusedForIdentity(string? licence, string standing, string shown) {
    using var tree = new TempTree();
    var sources = new FakeSources(tree.Root);
    sources.Licences["src/fletcher16.cs"] = licence;
    var result = Import(tree, ImportTesting.Entry(), sources);
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.LicenseBlocker));
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo($"'demo.checksum.fletcher16': 'src/fletcher16.cs' is {standing} under licence '{shown}'; taking 'identity' is not permitted"));
    Assert.That(tree.Exists(Document), Is.False);
  }

  [Test]
  public void TakingSourceFromAReferenceOnlyFile_IsRefused() {
    using var tree = new TempTree();
    var sources = new FakeSources(tree.Root);
    sources.Licences["src/reference_only.c"] = "GPL-2.0-only";
    var result = Import(tree, ImportTesting.Entry("demo.reference.sample", "src/reference_only.c"), sources);
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.LicenseBlocker));
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo("'demo.reference.sample': 'src/reference_only.c' is reference-only under licence 'GPL-2.0-only'; taking 'source' is not permitted"));
    Assert.That(Directory.Exists(tree.PathOf("spec")), Is.False);
  }

  [TestCase("[identity]", 0)]
  [TestCase("[identity, vectors]", 1)]
  public void AReferenceOnlyFile_GivesIdentityAndVectors_Blocked(string take, int vectors) {
    using var tree = new TempTree();
    var sources = new FakeSources(tree.Root);
    sources.Licences["src/reference_only.c"] = "GPL-2.0-only";
    var result = Import(tree, ImportTesting.Entry("demo.reference.sample", "src/reference_only.c"), sources, header: ImportTesting.Header.Replace("[identity, vectors, source]", take, StringComparison.Ordinal));
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.Success));
    var document = Written(tree, "spec/catalog/demo/reference/sample.yaml");
    Assert.That((document.Licence, document.Redistribution, document.Artifacts.Length, document.Vectors.Length), Is.EqualTo(("GPL-2.0-only", "blocked", 0, vectors)));
  }

  [Test]
  public void AReferenceOnlyFile_MayNotBecomeTheSourceByMerge() {
    using var tree = new TempTree();
    var sources = new FakeSources(tree.Root);
    sources.Licences["src/reference_only.c"] = "GPL-2.0-only";
    var result = Import(tree, ImportTesting.Entry("demo.reference.sample", "src/reference_only.c", extra: "    merge: source"), sources, header: ImportTesting.Header.Replace(", source]", "]", StringComparison.Ordinal));
    Assert.That(result.Diagnostics.Single().Message, Does.EndWith("taking 'merge: source' is not permitted"));
  }

  [TestCase("GPL-3.0-only", true)]
  [TestCase("LGPL-3.0-or-later", false)]
  public void AGplFile_CarriesTheOutputLabel(string licence, bool labelled) {
    using var tree = new TempTree();
    var sources = new FakeSources(tree.Root);
    sources.Licences["src/gpl_sample.c"] = licence;
    Import(tree, ImportTesting.Entry("demo.gpl.sample", "src/gpl_sample.c"), sources);
    var document = Written(tree, "spec/catalog/demo/gpl/sample.yaml");
    Assert.That(document.Obligations.Contains(FamilyImporter.GplLabel), Is.EqualTo(labelled));
    Assert.That(document.Artifacts, Is.EqualTo(new[] { new DocumentArtifact("notice", "src/gpl_sample.c"), new DocumentArtifact("source", "src/gpl_sample.c") }));
  }

  [Test]
  public void ALabelTheDescriptorWrites_IsNotRepeated() {
    using var tree = new TempTree();
    var sources = new FakeSources(tree.Root);
    sources.Licences["src/gpl_sample.c"] = "GPL-3.0-or-later";
    Import(tree, ImportTesting.Entry("demo.gpl.sample", "src/gpl_sample.c", extra: "    obligations: [{kind: output-licence, text: GPL-3.0-or-later, appliesTo: all}]"), sources);
    Assert.That(Written(tree, "spec/catalog/demo/gpl/sample.yaml").Obligations, Is.EqualTo(new[] { FamilyImporter.GplLabel }));
  }

  [Test]
  public void WithoutVectorsInTake_NoExtractorRuns() {
    using var tree = new TempTree();
    var runner = FakeRunner.Printing("C8F0");
    Import(tree, ImportTesting.Entry(vectors: ImportTesting.Reference), runner: runner, header: ImportTesting.Header.Replace("[identity, vectors, source]", "[identity]", StringComparison.Ordinal));
    Assert.That((runner.Runs.Count, Written(tree).Vectors.Length, Written(tree).Artifacts.Length), Is.EqualTo((0, 0, 1)));
  }

  [Test]
  public void AnUnregisteredProtocol_IsMalformed() {
    using var tree = new TempTree();
    var result = Import(tree, ImportTesting.Entry(vectors: ImportTesting.Published.Replace("extractor: published,", "extractor: published, protocol: nope,", StringComparison.Ordinal)));
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo("import of 'demo.checksum.fletcher16' failed: vector is malformed: protocol 'nope' is not registered in tooling/catalog/protocols.yaml"));
  }

  [Test]
  public void ARegisteredProtocol_PassesTheVectorThrough() {
    using var tree = new TempTree();
    var options = ImportTesting.Options(tree, new FakeSources(tree.Root), FakeRunner.Printing()) with { Protocols = ProtocolRegistry.Parse("schema: 1\nprotocols: [{name: round-trip, description: x}]\nbindings: []\n") };
    var result = new FamilyImporter().Import(ImportTesting.Descriptor(ImportTesting.Entry(vectors: ImportTesting.Published.Replace("extractor: published,", "extractor: published, protocol: round-trip,", StringComparison.Ordinal))), options);
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.Success));
  }

  [Test]
  public void TheRegistryOfTheTree_IsReadWhenNoneIsGiven() {
    using var tree = new TempTree();
    tree.Write(ProtocolRegistry.FilePath, "schema: 1\nprotocols: [{name: round-trip, description: x}]\nbindings: []\n");
    var options = ImportTesting.Options(tree, new FakeSources(tree.Root), FakeRunner.Printing()) with { Protocols = null };
    var result = new FamilyImporter().Import(ImportTesting.Descriptor(ImportTesting.Entry(vectors: ImportTesting.Published.Replace("extractor: published,", "extractor: published, protocol: round-trip,", StringComparison.Ordinal))), options);
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.Success));
  }

  [Test]
  public void AFailingExtractor_RefusesTheEntry() {
    using var tree = new TempTree();
    var runner = new FakeRunner((_, _) => new(ExtractorEnd.TimedOut, -1, "", ""));
    var result = Import(tree, ImportTesting.Entry(vectors: ImportTesting.Reference), runner: runner);
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo("import of 'demo.checksum.fletcher16' failed: timed out after 60 s"));
    Assert.That(tree.Exists(Document), Is.False);
  }

  [Test]
  public void AnEmptyOutput_IsMalformed() {
    using var tree = new TempTree();
    var result = Import(tree, ImportTesting.Entry(vectors: ImportTesting.Published.Replace("output: \"C8F0\"", "output: \"\"", StringComparison.Ordinal)));
    Assert.That(result.Diagnostics.Single().Message, Does.EndWith("vector is malformed: vector 0 of extractor 'published' has an empty output"));
  }

  [Test]
  public void AnEmptyInput_IsWrittenAsTheEmptyString() {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry(vectors: ImportTesting.Published.Replace("input: \"6162636465\"", "input: \"\"", StringComparison.Ordinal)));
    Assert.That(tree.Read(Document), Does.Contain("input: \"\", output: \"C8F0\""));
  }

  [Test]
  public void DisagreeingBlocks_RefuseTheEntry() {
    using var tree = new TempTree();
    var result = Import(tree, ImportTesting.Entry(vectors: ImportTesting.Published + "\n" + ImportTesting.Reference), runner: FakeRunner.Computing(_ => "C8F1"));
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo("'demo.checksum.fletcher16': vector for input 6162636465 is C8F1 here and C8F0 in family 'demo'"));
    Assert.That((tree.Exists(Document), result.Log.Single().Status), Is.EqualTo((false, "refused")));
  }

  [Test]
  public void TwoUpstreamBlocksThatDisagree_AreRefusedEvenWhenDemoting() {
    using var tree = new TempTree();
    var upstreamRun = ImportTesting.Reference.Replace("independent}", "upstream, onMismatch: demote}", StringComparison.Ordinal);
    var runner = new FakeRunner((toolchain, arguments) => toolchain == "node" ? new(ExtractorEnd.Exited, 0, "{\"index\":0,\"input\":\"6162636465\",\"expected\":\"C8F0\"}\n", "") : new(ExtractorEnd.Exited, 0, "C8F1\n", ""));
    var result = Import(tree, ImportTesting.Entry(vectors: ImportTesting.Upstream + "\n" + upstreamRun), runner: runner);
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("PLY0905"));
  }

  [Test]
  public void ADemotingUpstreamBlock_DropsItsValue_AndWritesADraft() {
    using var tree = new TempTree();
    var runner = FakeRunner.Printing("{\"index\":0,\"input\":\"6162636465\",\"expected\":\"C8F1\"}", "{\"index\":1,\"input\":\"61\",\"expected\":\"6161\"}");
    var result = Import(tree, ImportTesting.Entry(vectors: ImportTesting.Upstream.Replace("\"Fletcher-16\"}", "\"Fletcher-16\", onMismatch: demote}", StringComparison.Ordinal) + "\n" + ImportTesting.Published, extra: "    status: normative"), runner: runner);
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.Success));
    var document = Written(tree);
    Assert.That(document.Status, Is.EqualTo("draft"));
    Assert.That(document.Vectors.Select(vector => (vector.Input, vector.Output, vector.Origin)), Is.EqualTo(new[] { ("61", "6161", "upstream"), ("6162636465", "C8F0", "published") }));
    Assert.That(result.Log.Single(), Is.EqualTo(new ImportLogRecord("demo.checksum.fletcher16", "draft", 1, 1, 0, "differs", "input 6162636465: upstream C8F1, published C8F0")));
  }

  [Test]
  public void ANormativeEntryWithOnlyUpstreamVectors_IsRefused() {
    using var tree = new TempTree();
    var runner = FakeRunner.Printing("{\"index\":0,\"input\":\"61\",\"expected\":\"6161\"}");
    var result = Import(tree, ImportTesting.Entry(vectors: ImportTesting.Upstream, extra: "    status: normative"), runner: runner);
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo("'demo.checksum.fletcher16' is normative but has no vector of origin 'published' or 'independent'"));
    Assert.That(Import(tree, ImportTesting.Entry(vectors: ImportTesting.Upstream), runner: runner).ExitCode, Is.EqualTo(ExitCode.Success));
    Assert.That(Written(tree).Status, Is.EqualTo("draft"));
  }

  [Test]
  public void ANormativeEntryWithAPublishedVector_IsNormative() {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry(extra: "    status: normative"));
    Assert.That(Written(tree).Status, Is.EqualTo("normative"));
  }

  [TestCase(1024, false)]
  [TestCase(1025, true)]
  public void AVectorSideOverTheLimit_GoesToAVectorFile(int length, bool inFile) {
    using var tree = new TempTree();
    var input = new string('A', length * 2);
    var block = ImportTesting.Reference.Replace("[\"6162636465\"]", $"[\"{input}\", \"61\"]", StringComparison.Ordinal);
    var result = Import(tree, ImportTesting.Entry(vectors: block), runner: FakeRunner.Computing(_ => "C8F0"));
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.Success));
    var document = Written(tree);
    Assert.That((document.Vectors.Length, document.VectorSets.Length), Is.EqualTo(inFile ? (1, 1) : (2, 0)));
    if (!inFile)
      return;

    Assert.That(document.VectorSets[0], Is.EqualTo(new DocumentVectorSet("Fletcher16", "vectors/demo.checksum.fletcher16.vectors.json", "independent", $"reference-run: python {{root}}/ref.py {{input}}")));
    var file = VectorFile.Load(tree.PathOf("catalog/vectors/demo.checksum.fletcher16.vectors.json"));
    Assert.That((file.Fixture, file.Provenance.Kind, file.Vectors.Count), Is.EqualTo(("catalog.demo.checksum.fletcher16", "reference-run", 1)));
    Assert.That(Convert.ToHexString(file.Vectors[0].Input), Is.EqualTo(input));
  }

  [Test]
  public void LargeVectorsOfTwoBlocks_GoToTwoFiles() {
    using var tree = new TempTree();
    var large = new string('B', 2100);
    var first = ImportTesting.Reference.Replace("[\"6162636465\"]", $"[\"{large}\"]", StringComparison.Ordinal);
    var second = ImportTesting.Published.Replace("\"6162636465\"", $"\"{large}0A\"", StringComparison.Ordinal);
    Import(tree, ImportTesting.Entry(vectors: first + "\n" + second), runner: FakeRunner.Computing(_ => "C8F0"));
    Assert.That(Written(tree).VectorSets.Select(set => set.File), Is.EqualTo(new[] { "vectors/demo.checksum.fletcher16.vectors.json", "vectors/demo.checksum.fletcher16.2.vectors.json" }));
    Assert.That(VectorFile.Load(tree.PathOf("catalog/vectors/demo.checksum.fletcher16.2.vectors.json")).Provenance.Kind, Is.EqualTo("published"));
  }

  private const string Collision = """
    schema: 1
    family: demo-collision
    repository: Hawkynt/Polypiler
    issue: CAT-IMPORT-TOOL
    take: [identity, vectors, source]
    entries:
    """;

  [Test]
  public void AnIdOfAnotherFamily_IsRefusedWithoutMerge() {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry());
    var before = tree.Read(Document);
    var result = Import(tree, ImportTesting.Entry(path: "ref.py"), header: Collision);
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo("'demo.checksum.fletcher16' is already defined by family 'demo' (tests/demo.yaml)"));
    Assert.That(tree.Read(Document), Is.EqualTo(before));
  }

  [Test]
  public void AHandWrittenDocument_IsNamedAsSuch() {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry());
    tree.Write(Document, string.Join('\n', tree.Read(Document).Split('\n').Skip(1)));
    Assert.That(Import(tree, ImportTesting.Entry(path: "ref.py"), header: Collision).Diagnostics.Single().Message, Is.EqualTo($"'demo.checksum.fletcher16' is already defined by family 'hand-written' ({Document})"));
  }

  [Test]
  public void AnUnreadableDocument_IsACollision() {
    using var tree = new TempTree();
    tree.Write(Document, "id: [");
    Assert.That(Import(tree, ImportTesting.Entry()).Diagnostics.Single().Message, Does.StartWith($"'demo.checksum.fletcher16' is already defined by family 'hand-written' ({Document}, unreadable: not YAML"));
  }

  [Test]
  public void MergeAlternate_AddsTheFile_AndKeepsTheSource() {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry());
    var result = Import(tree, ImportTesting.Entry(path: "ref.py", vectors: ImportTesting.Published.Replace("6162636465", "61", StringComparison.Ordinal).Replace("C8F0", "6161", StringComparison.Ordinal), extra: "    merge: alternate"), header: Collision);
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.Success));
    var document = Written(tree);
    Assert.That((document.Family, document.Source.Path), Is.EqualTo(("demo", "src/fletcher16.cs")));
    Assert.That(document.Alternates, Is.EqualTo(new[] { new DocumentSource("Hawkynt/Polypiler", "b3a8a8e92cbca83475986391c3cac56f0b185d29", "ref.py", "csharp", null, "LGPL-3.0-or-later") }));
    Assert.That(document.Vectors.Select(vector => vector.Input), Is.EqualTo(new[] { "6162636465", "61" }));

    var before = tree.Read(Document);
    Import(tree, ImportTesting.Entry(path: "ref.py", vectors: ImportTesting.Published.Replace("6162636465", "61", StringComparison.Ordinal).Replace("C8F0", "6161", StringComparison.Ordinal), extra: "    merge: alternate"), header: Collision);
    Assert.That(tree.Read(Document), Is.EqualTo(before));
  }

  [Test]
  public void AContradictingVector_IsNeverMerged() {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry());
    var result = Import(tree, ImportTesting.Entry(path: "ref.py", vectors: ImportTesting.Published.Replace("C8F0", "C8F1", StringComparison.Ordinal), extra: "    merge: alternate"), header: Collision);
    Assert.That(result.Diagnostics.Single().Message, Is.EqualTo("'demo.checksum.fletcher16': vector for input 6162636465 is C8F1 here and C8F0 in family 'demo'"));
  }

  [Test]
  public void MergeSource_SwapsTheSource() {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry());
    var result = Import(tree, ImportTesting.Entry(path: "ref.py", extra: "    merge: source"), header: Collision);
    Assert.That(result.ExitCode, Is.EqualTo(ExitCode.Success));
    var document = Written(tree);
    Assert.That((document.Family, document.Source.Path, document.Alternates.Single().Path, document.Alternates.Single().Licence), Is.EqualTo(("demo-collision", "ref.py", "src/fletcher16.cs", "LGPL-3.0-or-later")));
    Assert.That(document.Vectors, Has.Length.EqualTo(1));
  }

  [Test]
  public void TwoReproducedInputs_AreCounted() {
    using var tree = new TempTree();
    var published = ImportTesting.Published.Replace("values: [{input: \"6162636465\", output: \"C8F0\"}]", "values: [{input: \"6162636465\", output: \"C8F0\"}, {input: \"61\", output: \"6161\"}]", StringComparison.Ordinal);
    var reference = ImportTesting.Reference.Replace("[\"6162636465\"]", "[\"6162636465\", \"61\"]", StringComparison.Ordinal);
    var result = Import(tree, ImportTesting.Entry(vectors: published + "\n" + reference), runner: FakeRunner.Computing(input => input == "61" ? "6161" : "C8F0"));
    Assert.That(result.Log.Single().Detail, Is.EqualTo("2 inputs reproduced"));
  }

  [TestCase("alternate", "demo")]
  [TestCase("source", "demo-collision")]
  public void AlternatesOfOtherRepositories_AreKept(string merge, string family) {
    using var tree = new TempTree();
    Import(tree, ImportTesting.Entry());
    var document = Written(tree) with { Alternates = [new("o/other", "0123456789abcdef0123456789abcdef01234567", "ref.py", "python", null, "MIT"), new("Hawkynt/Polypiler", "0123456789abcdef0123456789abcdef01234567", "x.py", "python", null, "MIT")] };
    tree.Write(Document, document.Write());
    Assert.That(Import(tree, ImportTesting.Entry(path: "ref.py", extra: $"    merge: {merge}"), header: Collision).ExitCode, Is.EqualTo(ExitCode.Success));
    var merged = Written(tree);
    Assert.That(merged.Family, Is.EqualTo(family));
    Assert.That(merged.Alternates.Select(alternate => (alternate.Repository, alternate.Path)).Take(2), Is.EqualTo(new[] { ("o/other", "ref.py"), ("Hawkynt/Polypiler", "x.py") }));
  }

}
