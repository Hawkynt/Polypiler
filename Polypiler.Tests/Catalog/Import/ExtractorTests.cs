using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Catalog.Import;
using Polypiler.Core;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tests.Catalog.Import;

/// <summary>The three extractors of #600 and the sandboxed runner, on fake processes.</summary>
[TestFixture]
public sealed class ExtractorTests {

  private static ExtractionRequest Request(string vectors, FakeRunner runner) {
    var entry = ImportTesting.Descriptor(ImportTesting.Entry(vectors: vectors)).Entries.Single();
    return new(entry, entry.Vectors[0], "/corpus/src/fletcher16.cs", "/tree", runner);
  }

  private static ExtractionResult CipherNode(FakeRunner runner) => new CipherNodeExtractor().Extract(Request(ImportTesting.Upstream, runner));

  private static ExtractionResult ReferenceRun(FakeRunner runner, string block = ImportTesting.Reference) => new ReferenceRunExtractor().Extract(Request(block, runner));

  [Test]
  public void CipherNode_ReadsTheLines_InOrder() {
    var runner = FakeRunner.Printing("{\"index\":0,\"input\":\"\",\"expected\":\"0001\"}", "", "{\"index\":1,\"input\":\"61\",\"expected\":\"6262\"}");
    var result = CipherNode(runner);
    Assert.That(result.Failure, Is.Null);
    Assert.That(result.Vectors.Select(vector => (vector.Export, vector.InputHex, vector.OutputHex, vector.Origin, vector.Reference)), Is.EqualTo(new[] {
      ("Fletcher16", "", "0001", VectorOrigin.Upstream, "src/fletcher16.cs#Fletcher-16[0]"),
      ("Fletcher16", "61", "6262", VectorOrigin.Upstream, "src/fletcher16.cs#Fletcher-16[1]")
    }));
    Assert.That(result.Provenance, Is.EqualTo(new Polypiler.Core.Verification.Oracles.VectorProvenance("upstream-embedded", "src/fletcher16.cs", "the test cases of 'Fletcher-16', read by tooling/catalog/extractors/cipher-node.mjs", "node")));
    Assert.That((runner.Runs.Single().Toolchain, runner.Runs.Single().Timeout), Is.EqualTo(("node", TimeSpan.FromSeconds(60))));
    Assert.That(runner.Runs.Single().Arguments, Is.EqualTo(new[] { System.IO.Path.Combine("/tree", "tooling", "catalog", "extractors", "cipher-node.mjs"), "/corpus/src/fletcher16.cs", "Fletcher-16" }));
    Assert.That(new CipherNodeExtractor().Name, Is.EqualTo("cipher-node"));
  }

  [TestCase(3, "", "algorithm 'Fletcher-16' is not registered by src/fletcher16.cs")]
  [TestCase(5, "loading\ncannot load it\n\n", "extractor 'cipher-node' exited with 5: cannot load it")]
  [TestCase(1, "", "extractor 'cipher-node' exited with 1")]
  public void CipherNode_ExitCodes_AreNamed(int code, string stderr, string failure)
    => Assert.That(CipherNode(new((_, _) => new(ExtractorEnd.Exited, code, "", stderr))).Failure, Is.EqualTo(failure));

  [Test]
  public void CipherNode_TimedOutOrUnableToRun_IsNamed() {
    Assert.That(CipherNode(new((_, _) => new(ExtractorEnd.TimedOut, -1, "", ""))).Failure, Is.EqualTo("timed out after 60 s"));
    Assert.That(CipherNode(new((_, _) => new(ExtractorEnd.Failed, -1, "", "", "no sandbox"))).Failure, Is.EqualTo("extractor 'cipher-node' could not run: no sandbox"));
  }

  [TestCase("not json")]
  [TestCase("[1]")]
  [TestCase("{\"index\":\"0\",\"input\":\"\",\"expected\":\"01\"}")]
  [TestCase("{\"index\":0,\"input\":1,\"expected\":\"01\"}")]
  [TestCase("{\"index\":0,\"input\":\"\",\"expected\":2}")]
  [TestCase("{\"input\":\"\",\"expected\":\"01\"}")]
  public void CipherNode_ALineOfTheWrongShape_IsMalformed(string line)
    => Assert.That(CipherNode(FakeRunner.Printing(line)).Failure, Is.EqualTo($"vector is malformed: '{line}' is not a line {{\"index\",\"input\",\"expected\"}}"));

  [TestCase("{\"index\":0,\"input\":\"6\",\"expected\":\"01\"}")]
  [TestCase("{\"index\":0,\"input\":\"\",\"expected\":\"0G\"}")]
  public void CipherNode_NonHex_IsRefused(string line)
    => Assert.That(CipherNode(FakeRunner.Printing(line)).Failure, Is.EqualTo("output is not hex"));

  [Test]
  public void CipherNode_NoLine_IsNoVector()
    => Assert.That(CipherNode(FakeRunner.Printing()).Failure, Is.EqualTo("extractor 'cipher-node' returned no vector"));

  [Test]
  public void ReferenceRun_RunsOncePerInput_WithThePlaceholdersReplaced() {
    var runner = FakeRunner.Computing(input => input.Length == 0 ? "0000" : "c8f0");
    var result = ReferenceRun(runner, ImportTesting.Reference.Replace("[\"6162636465\"]", "[\"6162636465\", \"\"]", StringComparison.Ordinal));
    Assert.That(runner.Runs.Select(run => run.Arguments), Is.EqualTo(new[] { new[] { "/tree/ref.py", "6162636465" }, new[] { "/tree/ref.py", "" } }));
    Assert.That(runner.Runs.Select(run => run.Toolchain), Is.EqualTo(new[] { "python", "python" }));
    Assert.That(result.Vectors.Select(vector => (vector.InputHex, vector.OutputHex, vector.Origin)), Is.EqualTo(new[] { ("6162636465", "C8F0", VectorOrigin.Independent), ("", "0000", VectorOrigin.Independent) }));
    Assert.That(result.Vectors[0].Reference, Is.EqualTo("reference-run: python {root}/ref.py {input}"));
    Assert.That(result.Provenance, Is.EqualTo(new Polypiler.Core.Verification.Oracles.VectorProvenance("reference-run", "python", "python {root}/ref.py {input}", "python")));
    Assert.That(new ReferenceRunExtractor().Name, Is.EqualTo("reference-run"));
  }

  [Test]
  public void ReferenceRun_KeepsTheDeclaredOrigin()
    => Assert.That(ReferenceRun(FakeRunner.Computing(_ => "00"), ImportTesting.Reference.Replace("independent", "upstream", StringComparison.Ordinal)).Vectors.Single().Origin, Is.EqualTo(VectorOrigin.Upstream));

  [TestCase("", "extractor 'reference-run' returned no vector")]
  [TestCase("C8F0\nC8F0\n", "output is not hex")]
  [TestCase("C8F", "output is not hex")]
  public void ReferenceRun_AnOutputOfTheWrongShape_IsRefused(string stdout, string failure)
    => Assert.That(ReferenceRun(new((_, _) => new(ExtractorEnd.Exited, 0, stdout, ""))).Failure, Is.EqualTo(failure));

  [Test]
  public void ReferenceRun_AFailingRun_IsNamed()
    => Assert.That(ReferenceRun(new((_, _) => new(ExtractorEnd.Exited, 2, "", "Traceback\nValueError: bad"))).Failure, Is.EqualTo("extractor 'reference-run' exited with 2: ValueError: bad"));

  [Test]
  public void ReferenceRun_WithoutInputs_IsNoVector()
    => Assert.That(ReferenceRun(FakeRunner.Printing(), ImportTesting.Reference.Replace("[\"6162636465\"]", "[]", StringComparison.Ordinal)).Failure, Is.EqualTo("extractor 'reference-run' returned no vector"));

  [Test]
  public void Published_GivesTheTypedValues() {
    var result = new PublishedExtractor().Extract(Request(ImportTesting.Published, FakeRunner.Printing()));
    Assert.That(result.Vectors.Single(), Is.EqualTo(result.Vectors.Single() with { Origin = VectorOrigin.Published, Reference = "Fletcher 1982" }));
    Assert.That((result.Vectors.Single().InputHex, result.Vectors.Single().OutputHex), Is.EqualTo(("6162636465", "C8F0")));
    Assert.That(result.Provenance!.Kind, Is.EqualTo("published"));
    Assert.That(new PublishedExtractor().Name, Is.EqualTo("published"));
  }

  [Test]
  public void NullRequests_Throw() {
    Assert.Throws<ArgumentNullException>(() => new CipherNodeExtractor().Extract(null!));
    Assert.Throws<ArgumentNullException>(() => new ReferenceRunExtractor().Extract(null!));
    Assert.Throws<ArgumentNullException>(() => new PublishedExtractor().Extract(null!));
  }

  [Test]
  public void LastError_IsTheLastNonEmptyLine() {
    Assert.That(new ExtractorRun(ExtractorEnd.Exited, 1, "", "a\r\nb  \n\n").LastError, Is.EqualTo("b"));
    Assert.That(new ExtractorRun(ExtractorEnd.Exited, 1, "", "").LastError, Is.Empty);
  }

  private sealed class FixedRunner(RunResult result) : ICrossLanguageRunner {

    public RunPlan? Plan { get; private set; }

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      this.Plan = plan;
      return Task.FromResult(result);
    }

  }

  private static RunResult Result(RunOutcome outcome, int exit = 0, string stdout = "", string stderr = "", params Diagnostic[] diagnostics)
    => new(outcome, exit, Encoding.UTF8.GetBytes(stdout), Encoding.UTF8.GetBytes(stderr), TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Isolated, diagnostics);

  [Test]
  public void TheSandboxedRunner_RunsAnUntrustedPlan_WithTheTimeLimit() {
    var inner = new FixedRunner(Result(RunOutcome.Completed, 3, "out", "err"));
    var run = new SandboxedExtractorRunner(inner).Run("node", ["a", "b"], TimeSpan.FromSeconds(60));
    Assert.That(run, Is.EqualTo(new ExtractorRun(ExtractorEnd.Exited, 3, "out", "err")));
    Assert.That((inner.Plan!.Trust, inner.Plan.Limits.WallTime, inner.Plan.Build.Count, inner.Plan.Files.Count), Is.EqualTo((TrustLevel.Untrusted, TimeSpan.FromSeconds(60), 0, 0)));
    Assert.That((inner.Plan.Execute.Toolchain, inner.Plan.Execute.Arguments), Is.EqualTo(("node", new[] { "a", "b" })));
  }

  [Test]
  public void TheSandboxedRunner_MapsTheOutcomes() {
    Assert.That(new SandboxedExtractorRunner(new FixedRunner(Result(RunOutcome.TimedOut))).Run("node", [], TimeSpan.FromSeconds(1)).End, Is.EqualTo(ExtractorEnd.TimedOut));
    var refused = Result(RunOutcome.Refused, diagnostics: [new Diagnostic("PLY0001", DiagnosticSeverity.Error, "no isolation"), new Diagnostic("PLY0002", DiagnosticSeverity.Error, "no node")]);
    Assert.That(new SandboxedExtractorRunner(new FixedRunner(refused)).Run("node", [], TimeSpan.FromSeconds(1)), Is.EqualTo(new ExtractorRun(ExtractorEnd.Failed, -1, "", "", "no isolation; no node")));
    Assert.That(new SandboxedExtractorRunner(new FixedRunner(Result(RunOutcome.MemoryExceeded))).Run("node", [], TimeSpan.FromSeconds(1)).Problem, Is.EqualTo("MemoryExceeded"));
    Assert.Throws<ArgumentNullException>(() => _ = new SandboxedExtractorRunner(null!));
  }

  [Test]
  public void ExtractionResults_AreBuilt() {
    Assert.That(ExtractionResult.Failed("why"), Is.EqualTo(new ExtractionResult([], null, "why")));
    Assert.That(ExtractionResult.Of([], new("published", "s", "d", "g")).Failure, Is.Null);
  }

}
