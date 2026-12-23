using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;

namespace Polypiler.Tests.Tooling.Corpus;

/// <summary>The matrix of the full cross-corpus layer (#30): its file, its checks, the minimum-pairs rule and the reading of a source harness.</summary>
[TestFixture]
public sealed class CorpusMatrixTests {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;
  private static readonly string _fixtures = Path.Combine(_root, "tests", "fixtures", "infra", "ci", "corpus");
  private static readonly CorpusManifest _corpus = CorpusManifest.Load(Path.Combine(_root, CorpusManifest.RepositoryPath));
  private static readonly HashSet<string> _toolchains = ["node", "git", "dotnet-sdk"];

  private string _directory = "";

  [SetUp]
  public void CreateDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-corpus-matrix-").FullName;

  [TearDown]
  public void DeleteDirectory() => Directory.Delete(this._directory, true);

  private static string Entry(string fixture, string toolchain = "node", string pairs = "[]") => $"""
      - fixture: {fixture}
        source:
          language: javascript
          profile: node-es2022
          toolchain: {toolchain}
          harness: tests/fixtures/infra/ci/corpus/run-cipher-vectors.mjs
        pairs: {pairs}
    """;

  private static string Matrix(params string[] entries) => "schema: 1\nentries:\n" + string.Join("\n", entries) + "\n";

  private static string Pair(string to, string profile) => $"{{to: {to}, targetProfile: {profile}, exports: [adler32], issue: E2E-JS-CS}}";

  private static (IReadOnlyList<string> Messages, CorpusMatrix? Matrix) Parse(string text) {
    var problems = CorpusMatrix.Parse(text, "m.yaml", _corpus, _toolchains, out var matrix);
    Assert.That(problems.Select(problem => problem.Code).Distinct(), Is.EqualTo(problems.Count == 0 ? Array.Empty<string>() : ["PLY0026"]));
    return ([.. problems.Select(problem => problem.Message)], matrix);
  }

  // The repository's matrix

  [Test]
  public void TheRepositorysMatrix_HasTheAdlerEntryWithoutPairs() {
    var problems = CorpusMatrix.Load(_root, _corpus, _toolchains, out var matrix);

    Assert.That(problems, Is.Empty);
    Assert.That(matrix!.Entries, Has.Count.EqualTo(1));
    var entry = matrix.Entries[0];
    Assert.That((entry.Fixture, entry.Source, entry.Pairs.Count), Is.EqualTo(("cipher.checksum.adler32", new CorpusMatrixSource("javascript", "node-es2022", "node", "tests/fixtures/infra/ci/corpus/run-cipher-vectors.mjs"), 0)));
    Assert.That(File.Exists(Path.Combine(_root, entry.Source.Harness)), Is.True);
    Assert.That(matrix.HasPairs, Is.False);
  }

  [Test]
  public void PairsAreRead() {
    var (messages, matrix) = Parse(Matrix(Entry("cipher.checksum.adler32", pairs: $"[{Pair("csharp", "net10")}, {Pair("rust", "rust2024")}]")));

    Assert.That(messages, Is.Empty);
    Assert.That(matrix!.Entries[0].Pairs[1], Is.EqualTo(new CorpusMatrixPair("rust", "rust2024", matrix.Entries[0].Pairs[1].Exports, "E2E-JS-CS")));
    Assert.That(matrix.Entries[0].Pairs[1].Exports, Is.EqualTo(new[] { "adler32" }));
    Assert.That(matrix.HasPairs, Is.True);
  }

  // 7, 13 - what the checks refuse

  [TestCase("matrix-empty.yaml", "tests/fixtures/infra/ci/corpus/matrix-empty.yaml: matrix is empty")]
  [TestCase("matrix-unknown-fixture.yaml", "tests/fixtures/infra/ci/corpus/matrix-unknown-fixture.yaml: unknown fixture 'cipher.checksum.adler33'")]
  [TestCase("matrix-unknown-toolchain.yaml", "tests/fixtures/infra/ci/corpus/matrix-unknown-toolchain.yaml: fixture 'cipher.checksum.adler32': unknown toolchain 'deno'")]
  [TestCase("matrix-unsorted.yaml", "tests/fixtures/infra/ci/corpus/matrix-unsorted.yaml: the entries are not sorted by fixture: 'cipher.checksum.adler32' before 'cipher.algorithms'")]
  public void AMatrixFixture_IsRefusedWithItsReason(string file, string message) {
    var problems = CorpusMatrix.Parse(File.ReadAllText(Path.Combine(_fixtures, file)), $"tests/fixtures/infra/ci/corpus/{file}", _corpus, _toolchains, out var matrix);

    Assert.That(problems.Select(problem => $"{problem.Code}: {problem.Message}"), Is.EqualTo(new[] { "PLY0026: corpus manifest invalid: " + message }));
    Assert.That(matrix, Is.Null);
  }

  [TestCase("net10", "net10", "'csharp net10' before 'csharp net10'")]
  [TestCase("net48", "net10", "'csharp net48' before 'csharp net10'")]
  public void UnsortedOrRepeatedPairs_AreRefused(string first, string second, string expected) {
    var (messages, _) = Parse(Matrix(Entry("cipher.checksum.adler32", pairs: $"[{Pair("csharp", first)}, {Pair("csharp", second)}]")));

    Assert.That(messages.Single(), Does.EndWith(expected));
  }

  [Test]
  public void PairsOfOneTarget_AreSortedByTargetProfile_AndTargetsByName() {
    Assert.That(Parse(Matrix(Entry("cipher.checksum.adler32", pairs: $"[{Pair("rust", "a")}, {Pair("csharp", "b")}]"))).Messages.Single(), Does.EndWith("'rust a' before 'csharp b'"));
    Assert.That(Parse(Matrix(Entry("cipher.checksum.adler32", pairs: $"[{Pair("csharp", "b")}, {Pair("rust", "a")}]"))).Messages, Is.Empty);
  }

  [TestCase("schema: 1\nentries: [{fixture: cipher.checksum.adler32, pairs: []}]\n", "/entries/0")]
  [TestCase("schema: 2\nentries: []\n", "/schema")]
  [TestCase("schema: 1\nentries: []\nextra: 1\n", "/extra")]
  [TestCase("schema: 1\nentries: [", "")]
  public void ASchemaOrYamlError_IsPly0026(string text, string pointer) {
    var (messages, matrix) = Parse(text);

    Assert.That(messages, Is.Not.Empty);
    Assert.That(messages[0], Does.StartWith("corpus manifest invalid: m.yaml: " + pointer));
    Assert.That(matrix, Is.Null);
  }

  [Test]
  public void AMissingFile_IsPly0026() {
    var problems = CorpusMatrix.Load(this._directory, _corpus, _toolchains, out var matrix);

    Assert.That(problems.Single().Code, Is.EqualTo("PLY0026"));
    Assert.That(problems.Single().Message, Does.Contain("tooling/corpus/matrix.yaml: cannot be read"));
    Assert.That(matrix, Is.Null);
  }

  // 10 - the minimum-pairs rule

  [Test]
  public void WithoutAnyPair_AnEntryInOneLanguage_IsANotice() {
    var (notices, errors) = Parse(Matrix(Entry("cipher.checksum.adler32"))).Matrix!.MinimumPairs();

    Assert.That(notices, Is.EqualTo(new[] { "corpus fixture 'cipher.checksum.adler32' runs in one language only (javascript); PRD §7.1 item 7 asks for at least two" }));
    Assert.That(errors, Is.Empty);
  }

  [Test]
  public void OnceAPairExists_AnEntryInOneLanguage_IsPly0076() {
    var matrix = Parse(Matrix(Entry("cipher.algorithms"), Entry("cipher.checksum.adler32", pairs: $"[{Pair("csharp", "net10")}]"))).Matrix!;
    var (notices, errors) = matrix.MinimumPairs();

    Assert.That(notices, Is.Empty);
    Assert.That(errors.Select(error => $"{error.Code}: {error.Message}"), Is.EqualTo(new[] { "PLY0076: corpus fixture 'cipher.algorithms' runs in one language only (javascript); PRD §7.1 item 7 asks for at least two" }));
  }

  // 8, 9, 11 - what a source harness says

  [TestCase("a\t0\tpass\t01\t01\n1 vectors, 0 failed\n", 0, null)]
  [TestCase("11 vectors, 0 failed\r\n", 0, null)]
  [TestCase("0 vectors, 0 failed\n", 0, "source harness ran no vectors")]
  [TestCase("0 vectors, 0 failed\n", 1, "source harness ran no vectors")]
  [TestCase("11 vectors, 1 failed\n", 1, "source vectors failed: 1 of 11")]
  [TestCase("1 vectors, 1 failed\n", 0, "source vectors failed: 1 of 1")]
  [TestCase("done\n", 0, "source harness output not understood")]
  [TestCase("", 0, "source harness output not understood")]
  [TestCase("", 2, "source harness exited with 2 without a summary")]
  [TestCase("11 vectors, 0 failed\n", 3, "source harness exited with 3 after '11 vectors, 0 failed'")]
  public void TheSummaryLine_DecidesASourceRun(string output, int exitCode, string? failure) {
    Assert.That(CorpusMatrix.SourceFailure(output, exitCode), Is.EqualTo(failure));
  }

  [Test]
  public void NullArguments_AreRefused() {
    Assert.That(() => CorpusMatrix.Load(null!, _corpus, _toolchains, out _), Throws.ArgumentNullException);
    Assert.That(() => CorpusMatrix.Parse(null!, "m", _corpus, _toolchains, out _), Throws.ArgumentNullException);
    Assert.That(() => CorpusMatrix.Parse("", null!, _corpus, _toolchains, out _), Throws.ArgumentNullException);
    Assert.That(() => CorpusMatrix.Parse("", "m", null!, _toolchains, out _), Throws.ArgumentNullException);
    Assert.That(() => CorpusMatrix.Parse("", "m", _corpus, null!, out _), Throws.ArgumentNullException);
    Assert.That(() => CorpusMatrix.SourceFailure(null!, 0), Throws.ArgumentNullException);
  }

  // ci audit

  /// <summary>The passing audit tree of the core layer, with the repository's corpus manifest and a matrix.</summary>
  private string AuditTree(string? matrix, bool corpus = true) {
    var tree = Path.Combine(_root, "tests", "fixtures", "infra", "ci", "core", "audit-ok");
    foreach (var file in Directory.EnumerateFiles(tree, "*", SearchOption.AllDirectories)) {
      var target = Path.Combine(this._directory, Path.GetRelativePath(tree, file));
      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Copy(file, target);
    }

    Directory.CreateDirectory(Path.Combine(this._directory, "tooling", "corpus"));
    if (corpus)
      File.Copy(Path.Combine(_root, CorpusManifest.RepositoryPath), Path.Combine(this._directory, CorpusManifest.RepositoryPath));
    if (matrix is not null)
      File.WriteAllText(Path.Combine(this._directory, CorpusMatrix.RepositoryPath), matrix);
    return this._directory;
  }

  [Test]
  public void TheAudit_ChecksTheMatrix_AndGivesTheNotices() {
    var clean = CiAudit.Run(this.AuditTree(Matrix(Entry("cipher.checksum.adler32", toolchain: "dotnet-sdk"))));

    Assert.That(clean.Problems, Is.Empty);
    Assert.That(clean.Notices, Has.Count.EqualTo(1));
  }

  [Test]
  public void TheAudit_ReportsAnInvalidMatrix_AndAMissingPair() {
    var invalid = CiAudit.Run(this.AuditTree(Matrix(Entry("cipher.checksum.adler33", toolchain: "dotnet-sdk"))));
    Assert.That(invalid.Problems.Select(problem => problem.Code), Is.EqualTo(new[] { "PLY0026" }));
    Assert.That(invalid.Notices, Is.Empty);

    File.WriteAllText(Path.Combine(this._directory, CorpusMatrix.RepositoryPath), Matrix(Entry("cipher.algorithms", toolchain: "dotnet-sdk"), Entry("cipher.checksum.adler32", toolchain: "dotnet-sdk", pairs: $"[{Pair("csharp", "net10")}]")));
    Assert.That(CiAudit.Run(this._directory).Problems.Select(problem => problem.Code), Is.EqualTo(new[] { "PLY0076" }));
  }

  [Test]
  public void TheAudit_WithoutAMatrix_OrWithoutTheCorpus() {
    Assert.That(CiAudit.Run(this.AuditTree(null)) is { Problems.Count: 0, Notices.Count: 0 }, Is.True);
    File.WriteAllText(Path.Combine(this._directory, CorpusMatrix.RepositoryPath), Matrix(Entry("cipher.checksum.adler32", toolchain: "dotnet-sdk")));
    File.Delete(Path.Combine(this._directory, CorpusManifest.RepositoryPath));

    Assert.That(CiAudit.Run(this._directory).Problems.Select(problem => problem.Code), Is.EqualTo(new[] { "PLY0026" }));
  }

  [Test]
  public void TheAuditCommand_PrintsTheNoticeOnStandardError_AndPasses() {
    this.AuditTree(Matrix(Entry("cipher.checksum.adler32", toolchain: "dotnet-sdk")));
    var output = new StringWriter();
    var error = new StringWriter();

    Assert.That(CiCommand.Run(["audit", "--root", this._directory], output, error), Is.Zero, error.ToString());
    Assert.That(error.ToString(), Does.Contain("polypiler-tooling: notice: corpus fixture 'cipher.checksum.adler32' runs in one language only"));
    Assert.That(output.ToString(), Does.EndWith("categories, 0 problems" + Environment.NewLine));
  }

}
