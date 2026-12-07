using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Support;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Infra.Ci;

/// <summary>
/// The full cross-corpus layer (#30): one case per entry of <c>tooling/corpus/matrix.yaml</c>. Each runs the
/// fixture's own vectors through its source harness in the sandbox on the pinned runtime and fails with
/// why when they do not all pass - before any pair is attempted - and then checks every pair of the entry
/// as <see cref="CorpusLayer.CheckPair"/> does. A corpus that is not imported fails, it is never skipped.
/// The rows of the test design that the feature does not hold run on the fixture harnesses of
/// <c>tests/fixtures/infra/ci/corpus/harness</c> and the fake pair.
/// </summary>
[TestFixture]
[Layer("corpus")]
public sealed class CorpusMatrixTests {

  private static string Root => PrototypeFixture.RepositoryRoot;

  private static CorpusMatrix Matrix() {
    var corpus = CorpusManifest.Load(Path.Combine(Root, CorpusManifest.RepositoryPath));
    var keys = ToolchainLock.Load(Path.Combine(Root, ToolchainLock.RepositoryPath)).Entries.Select(entry => entry.Key).ToHashSet();
    var problems = CorpusMatrix.Load(Root, corpus, keys, out var matrix);
    Assert.That(problems.Select(problem => problem.Message), Is.Empty);
    return matrix!;
  }

  private static IEnumerable<TestCaseData> Entries()
    => Matrix().Entries.Select(entry => new TestCaseData(entry.Fixture).SetName($"TheEntry_PassesItsVectorsAndItsPairs({entry.Fixture})"));

  /// <summary>
  /// An entry of the matrix: its vectors in its source language, then each of its pairs, whose gate
  /// records go to the shared gate directory (<see cref="GateLog.Directory"/>). That directory exists
  /// once an entry ran, even one with no pairs, since the layer's job holds it against the capability
  /// report afterwards (<c>report capabilities --gates artifacts/gates --check</c>).
  /// </summary>
  [TestCaseSource(nameof(Entries)), Category("EndToEnd"), RequiresToolchain("node")]
  public void TheEntry_PassesItsVectorsAndItsPairs(string fixture) {
    Directory.CreateDirectory(GateLog.Directory);
    var entry = Matrix().Entries.Single(candidate => candidate.Fixture == fixture);
    var source = CorpusLayer.RunSource(entry);
    Assert.That(CorpusLayer.SourceFailure(source), Is.Null, Encoding.UTF8.GetString(source.Stdout.Span));
    TestContext.Out.Write(Encoding.UTF8.GetString(source.Stdout.Span));

    var file = CorpusFixture.Open(fixture);
    foreach (var pair in entry.Pairs) {
      var scratch = Directory.CreateTempSubdirectory("polypiler-corpus-pair-").FullName;
      try {
        Assert.That(CorpusLayer.CheckPair(entry, pair, scratch, output => CorpusLayer.Translate(entry, pair, file, output), GateLog.Directory), Is.Null, $"{pair.To} {pair.TargetProfile}");
      } finally {
        Directory.Delete(scratch, true);
      }
    }
  }

  private static CorpusMatrixEntry Entry(string harness, params CorpusMatrixPair[] pairs)
    => new("cipher.checksum.adler32", new("javascript", "node-es2022", "node", $"tests/fixtures/infra/ci/corpus/{harness}"), pairs);

  private static CorpusMatrixPair Fake(string kind) => new(CorpusLayer.FakePair, kind, ["adler32"], "INFRA-CI-CORPUS");

  /// <summary>Test design 8, 9, 11: the boundaries of what a harness reports.</summary>
  [TestCase("harness/one.mjs", null)]
  [TestCase("harness/none.mjs", "source harness ran no vectors")]
  [TestCase("harness/fails.mjs", "source vectors failed: 1 of 1")]
  [TestCase("harness/malformed.mjs", "source harness output not understood")]
  [Category("EndToEnd"), RequiresToolchain("node")]
  public void AHarnessReport_DecidesTheEntry(string harness, string? failure)
    => Assert.That(CorpusLayer.SourceFailure(CorpusLayer.RunSource(Entry(harness))), Is.EqualTo(failure));

  /// <summary>Test design 12: a harness that does not end is stopped by the runner's time limit.</summary>
  [Test, Category("EndToEnd"), RequiresToolchain("node")]
  public void AnEndlessHarness_IsStoppedByTheTimeLimit() {
    var result = CorpusLayer.RunSource(Entry("harness/endless.mjs"), RunnerTesting.Limits(wallTime: System.TimeSpan.FromSeconds(3)));

    Assert.That(result.Outcome, Is.EqualTo(RunOutcome.TimedOut));
    Assert.That(CorpusLayer.SourceFailure(result), Does.StartWith("source harness TimedOut: PLY0031"));
  }

  /// <summary>Test design 2, 4, 5: what a pair has to show, and its gate evidence only when it does.</summary>
  [TestCase("ok", null)]
  [TestCase("executed", "pair javascript -> fake-pair: manifest state executed")]
  [TestCase("exit4", "pair javascript -> fake-pair ended with exit code 4")]
  [TestCase("exit5", "pair javascript -> fake-pair ended with exit code 5")]
  [TestCase("timestamped", "pair javascript -> fake-pair does not rebuild: ")]
  [Category("EndToEnd"), RequiresToolchain("node")]
  public void APair_PassesOnlyVerifiedReproducibleAndLicensed(string kind, string? failure) {
    var entry = Entry("run-cipher-vectors.mjs", Fake(kind));
    var scratch = Directory.CreateTempSubdirectory("polypiler-corpus-pair-").FullName;
    try {
      var result = CorpusLayer.CheckPair(entry, entry.Pairs[0], scratch, output => CorpusLayer.Translate(entry, entry.Pairs[0], "adler.js", output));
      if (failure is null) {
        Assert.That(result, Is.Null);
        Assert.That(Directory.GetFiles(Path.Combine(scratch, "gates"), "*.json"), Has.Length.EqualTo(1));
      } else {
        Assert.That(result, Does.StartWith(failure));
        Assert.That(Directory.Exists(Path.Combine(scratch, "gates")), Is.False);
      }

      if (kind == "timestamped")
        Assert.That(result, Does.Contain("PLY0036"));
    } finally {
      Directory.Delete(scratch, true);
    }
  }

}
