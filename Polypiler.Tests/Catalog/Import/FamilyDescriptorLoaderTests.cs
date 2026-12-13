using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Catalog.Import;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Catalog.Import;

/// <summary><see cref="FamilyDescriptorLoader"/> (#600): the fixtures load, and every malformed descriptor names where and why.</summary>
[TestFixture]
public sealed class FamilyDescriptorLoaderTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "catalog", "import");

  private static FamilyDescriptorException Refused(string text) => Assert.Throws<FamilyDescriptorException>(() => FamilyDescriptorLoader.Parse(text, "f.yaml"))!;

  [Test]
  public void TheCipherFixture_Loads() {
    var family = FamilyDescriptorLoader.Load(Path.Combine(_fixtures, "cipher-adler.yaml"), "cipher-adler.yaml");
    Assert.That((family.Family, family.Repository, family.Issue, family.Take, family.File), Is.EqualTo(("cipher-checksum", "Hawkynt/Hawkynt.github.io", "CAT-IMP-CIPHER-CHECKSUM", TakeParts.Identity | TakeParts.Vectors | TakeParts.Source, "cipher-adler.yaml")));
    var entry = family.Entries.Single();
    Assert.That((entry.Id.Value, entry.Title, entry.Profile, entry.Exactness, entry.Merge, entry.Status), Is.EqualTo(("checksum.adler32", "Adler-32", "node-es2022", "exact", MergeMode.None, EntryStatus.Draft)));
    Assert.That((entry.Aliases, entry.Tags, entry.Requires), Is.EqualTo((new[] { "adler" }, new[] { "checksum", "zlib" }, new[] { "TYPES.u32" })));
    Assert.That(entry.Vectors.Select(block => (block.Extractor, block.Protocol, block.IsUpstream)), Is.EqualTo(new[] { ("cipher-node", "direct", true), ("published", "direct", false) }));
    Assert.That(entry.Vectors[0].Algorithm, Is.EqualTo("Adler-32"));
    Assert.That(Convert.ToHexString(entry.Vectors[1].Values.Single().Output.AsSpan()), Is.EqualTo("024D0127"));
  }

  [Test]
  public void TheDemoFixture_Loads_AndIsTheCommittedDemo() {
    var family = FamilyDescriptorLoader.Load(Path.Combine(_fixtures, "demo.yaml"), "demo.yaml");
    var block = family.Entries.Single().Vectors[1];
    Assert.That((block.Toolchain, block.Implementation, block.Inputs.Length, block.IsUpstream, block.OnMismatch), Is.EqualTo(("python", VectorOrigin.Independent, 3, false, MismatchPolicy.Fail)));
    Assert.That(block.Command, Is.EqualTo(new[] { "{root}/tests/fixtures/catalog/import/fletcher16_ref.py", "{input}" }));
    Assert.That(block.Inputs[1], Is.Empty);
    Assert.That(File.ReadAllText(Path.Combine(_fixtures, "demo.yaml")), Is.EqualTo(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tooling", "catalog", "families", "demo.yaml"))));
  }

  [TestCase("take-source-reference-only.yaml")]
  [TestCase("only-upstream.yaml")]
  [TestCase("collision.yaml")]
  [TestCase("no-tests.yaml")]
  public void EveryRefusalFixture_Loads(string name)
    => Assert.That(FamilyDescriptorLoader.Load(Path.Combine(_fixtures, name), name).Entries, Has.Length.EqualTo(1));

  [Test]
  public void AllFields_AreRead() {
    var family = ImportTesting.Descriptor(ImportTesting.Entry(vectors: """
          - {extractor: reference-run, export: Fletcher16, toolchain: node, command: ["{input}"], inputs: [], implementation: upstream, protocol: round-trip, onMismatch: demote}
    """, extra: """
        profile: net10
        variants: [{name: wide, parameters: {width: "32"}}]
        obligations: [{kind: notice, text: keep it, appliesTo: all}]
        merge: alternate
        status: normative
        aliases: [a, b]
    """), ImportTesting.Header.Replace("[identity, vectors, source]", "[identity]", StringComparison.Ordinal));
    var entry = family.Entries.Single();
    Assert.That(family.Take, Is.EqualTo(TakeParts.Identity));
    Assert.That((entry.Profile, entry.Variants.Single().Name, entry.Variants.Single().Parameters["width"], entry.Obligations.Single().Text, entry.Merge, entry.Status), Is.EqualTo(("net10", "wide", "32", "keep it", MergeMode.Alternate, EntryStatus.Normative)));
    var block = entry.Vectors.Single();
    Assert.That((block.Implementation, block.Protocol, block.OnMismatch, block.IsUpstream), Is.EqualTo((VectorOrigin.Upstream, "round-trip", MismatchPolicy.Demote, true)));
    Assert.That(ImportTesting.Descriptor(ImportTesting.Entry(extra: "    merge: source")).Entries.Single().Merge, Is.EqualTo(MergeMode.Source));
  }

  [Test]
  public void ToleranceExactness_IsKept() {
    var text = ImportTesting.Header + "\n" + ImportTesting.Entry().Replace("exactness: bit-exact", "exactness: tolerance", StringComparison.Ordinal);
    Assert.That(FamilyDescriptorLoader.Parse(text, "f").Entries.Single().Exactness, Is.EqualTo("tolerance"));
  }

  [TestCase("a: [", "", "not YAML")]
  [TestCase("", "", "expected one YAML document")]
  [TestCase("[1]", "", "expected a mapping")]
  [TestCase("schema: 2", "/schema", "expected 1")]
  [TestCase("schema: 1\nfamily: X", "/family", "'X' is not [a-z][a-z0-9-]*")]
  [TestCase("schema: 1\nfamily: x\nrepository: nope", "/repository", "'nope' is not owner/name")]
  [TestCase("schema: 1\nfamily: x\nrepository: o/r\nissue: ''", "/issue", "must not be empty")]
  [TestCase("schema: 1\nfamily: x\nrepository: o/r\nissue: i\ntake: [vectors]\nentries: []", "/take", "'identity' is mandatory")]
  [TestCase("schema: 1\nfamily: x\nrepository: o/r\nissue: i\ntake: [identity, all]\nentries: []", "/take/1", "'all' is not one of identity, vectors, source")]
  [TestCase("schema: 1\nfamily: x\nrepository: o/r\nissue: i\ntake: [identity, identity]\nentries: []", "/take/1", "'identity' is listed twice")]
  [TestCase("schema: 1\nfamily: x\nrepository: o/r\nissue: i\ntake: identity\nentries: []", "/take", "expected a list")]
  [TestCase("schema: 1\nfamily: x\nrepository: o/r\nissue: i\ntake: [[identity]]\nentries: []", "/take/0", "expected a scalar")]
  [TestCase("schema: 1\nfamily: x\nrepository: o/r\nissue: i\ntake: [identity]", "", "missing key 'entries'")]
  [TestCase("schema: 1\nfamily: x\nrepository: o/r\nissue: i\ntake: [identity]\nentries: []\nextra: 1", "/extra", "unknown key")]
  public void AMalformedHead_IsRefused(string text, string pointer, string reason) {
    var exception = Refused(text);
    Assert.That((exception.Pointer, exception.Message), Is.EqualTo((pointer, $"{pointer}: {exception.Reason}")));
    Assert.That(exception.Reason, Does.StartWith(reason));
  }

  [TestCase("- id: x\n  title: t", "/entries/0", "missing key 'summary'")]
  [TestCase("- id: Bad\n  title: t\n  summary: s\n  path: p\n  language: c\n  exports: []\n  determinism: deterministic\n  exactness: exact\n  vectors: []", "/entries/0/id", "'Bad' is no algorithm ID")]
  public void AMalformedEntry_IsRefused(string entries, string pointer, string reason) {
    var exception = Refused(ImportTesting.Header + "\n" + string.Join('\n', entries.Split('\n').Select(line => "  " + line)));
    Assert.That(exception.Pointer, Is.EqualTo(pointer));
    Assert.That(exception.Reason, Does.StartWith(reason));
  }

  private static FamilyDescriptorException RefusedEntry(string from, string to)
    => Refused(ImportTesting.Header + "\n" + ImportTesting.Entry().Replace(from, to, StringComparison.Ordinal));

  [TestCase("summary: Fletcher-16 checksum", "summary: \"{0}\"", "/entries/0/summary", "longer than 200 characters")]
  [TestCase("exports: [{name: Fletcher16, signature: \"(bytes: u8[]) -> u16\"}]", "exports: []", "/entries/0/exports", "at least one export is needed")]
  [TestCase("name: Fletcher16", "name: 1x", "/entries/0/exports/0/name", "'1x' is not [A-Za-z_][A-Za-z0-9_]*")]
  [TestCase("path: src/fletcher16.cs", "path: /abs", "/entries/0/path", "'/abs' is not a repository-relative path")]
  [TestCase("language: csharp", "language: C#", "/entries/0/language", "'C#' is not [a-z][a-z0-9-]*")]
  [TestCase("determinism: deterministic", "determinism: maybe", "/entries/0/determinism", "'maybe' is not one of deterministic, seeded, nondeterministic")]
  [TestCase("exactness: bit-exact", "exactness: close", "/entries/0/exactness", "'close' is not one of bit-exact, exact, tolerance")]
  [TestCase("exactness: bit-exact", "exactness: exact\n    merge: maybe", "/entries/0/merge", "'maybe' is not one of none, alternate, source")]
  [TestCase("exactness: bit-exact", "exactness: exact\n    status: final", "/entries/0/status", "'final' is not one of draft, normative")]
  [TestCase("exactness: bit-exact", "exactness: exact\n    tags: [a, a]", "/entries/0/tags", "a key is listed twice")]
  [TestCase("exactness: bit-exact", "exactness: exact\n    aliases: [\"\"]", "/entries/0/aliases", "every key has 1 to 64 characters")]
  [TestCase("exactness: bit-exact", "exactness: exact\n    variants: [{name: w, parameters: [1]}]", "/entries/0/variants/0/parameters", "expected a mapping")]
  [TestCase("exactness: bit-exact", "exactness: exact\n    obligations: [{kind: notice, text: t}]", "/entries/0/obligations/0", "missing key 'appliesTo'")]
  [TestCase("extractor: published,", "extractor: guess,", "/entries/0/vectors/0/extractor", "'guess' is not one of cipher-node, published, reference-run")]
  [TestCase("extractor: published,", "extractor: published, algorithm: x,", "/entries/0/vectors/0/algorithm", "extractor 'published' takes no 'algorithm'")]
  [TestCase("reference: \"Fletcher 1982\", ", "", "/entries/0/vectors/0", "extractor 'published' needs 'reference'")]
  [TestCase("export: Fletcher16,", "export: Other,", "/entries/0/vectors/0/export", "'Other' is not an export of the entry")]
  [TestCase("values: [{input: \"6162636465\", output: \"C8F0\"}]", "values: []", "/entries/0/vectors/0/values", "at least one value is needed")]
  [TestCase("output: \"C8F0\"", "output: \"C8F\"", "/entries/0/vectors/0/values/0/output", "'C8F' is not hex bytes")]
  [TestCase("extractor: published,", "extractor: published, protocol: Nope,", "/entries/0/vectors/0/protocol", "'Nope' is not [a-z][a-z0-9-]*")]
  [TestCase("extractor: published,", "extractor: published, onMismatch: ignore,", "/entries/0/vectors/0/onMismatch", "'ignore' is not one of fail, demote")]
  public void AMalformedField_IsRefused(string from, string to, string pointer, string reason) {
    var exception = RefusedEntry(from, to.Replace("{0}", new string('x', 201), StringComparison.Ordinal));
    Assert.That(exception.Pointer, Is.EqualTo(pointer));
    Assert.That(exception.Reason, Does.StartWith(reason));
  }

  [TestCase("command: [\"{root}/ref.py\", \"{input}\"]", "command: []", "/entries/0/vectors/0/command", "at least one argument is needed")]
  [TestCase("command: [\"{root}/ref.py\", \"{input}\"]", "command: [\"{root}/ref.py\"]", "/entries/0/vectors/0/command", "no argument holds {input}")]
  [TestCase("inputs: [\"6162636465\"]", "inputs: [\"zz\"]", "/entries/0/vectors/0/inputs/0", "'zz' is not hex bytes")]
  [TestCase("toolchain: python", "toolchain: Python", "/entries/0/vectors/0/toolchain", "'Python' is not a toolchain key")]
  [TestCase("implementation: independent", "implementation: mine", "/entries/0/vectors/0/implementation", "'mine' is not one of upstream, independent")]
  public void AMalformedReferenceRun_IsRefused(string from, string to, string pointer, string reason) {
    var exception = Refused(ImportTesting.Header + "\n" + ImportTesting.Entry(vectors: ImportTesting.Reference).Replace(from, to, StringComparison.Ordinal));
    Assert.That((exception.Pointer, exception.Reason.StartsWith(reason, StringComparison.Ordinal)), Is.EqualTo((pointer, true)), exception.Reason);
  }

  [Test]
  public void ATwiceListedId_IsRefused()
    => Assert.That(Refused(ImportTesting.Header + "\n" + ImportTesting.Entry() + "\n" + ImportTesting.Entry()).Reason, Is.EqualTo("the ID 'demo.checksum.fletcher16' is listed more than once"));

  [Test]
  public void NullArguments_Throw() {
    Assert.Throws<ArgumentNullException>(() => FamilyDescriptorLoader.Parse(null!, "f"));
    Assert.Throws<ArgumentNullException>(() => FamilyDescriptorLoader.Parse("", null!));
  }

  [Test]
  public void AMissingScalarKey_IsNamed()
    => Assert.That(Refused("schema: 1\nrepository: o/r").Reason, Is.EqualTo("missing key 'family'"));

  [Test]
  public void AScalarKeyOfTheWrongShape_IsRefused()
    => Assert.That(Refused("schema: [1]").Pointer, Is.EqualTo("/schema"));

  [Test]
  public void ANonScalarKey_IsRefused()
    => Assert.That(Refused("? [a]\n: 1").Reason, Is.EqualTo("expected a scalar"));

}
