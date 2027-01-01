using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Support;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Corpus;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra.Ci;

/// <summary>
/// The steps of <c>tests/features/infra/infra-ci-corpus.feature</c>. A source harness runs in the sandbox on
/// the files of the repository's imported corpus; a pair runs as <see cref="CorpusLayer.CheckPair"/> runs
/// it, its gates in the scenario's workspace; the commands run the real <c>polypiler-tooling</c> on a
/// workspace that holds what the command reads.
/// </summary>
[Binding, Scope(Feature = "Full cross-corpus CI layer")]
public sealed class CorpusLayerSteps(ScenarioWorkspace workspace, CommandLog log) {

  private static string Root => PrototypeFixture.RepositoryRoot;

  private CorpusMatrixEntry? _entry;
  private string _output = "";
  private string? _sourceFailure;
  private string? _pairFailure;
  private int _translations;

  [Given("^the corpus fixture " + StepText.Quoted + " imported at commit " + StepText.Quoted + "$")]
  public void Imported(string fixture, string commit) {
    var file = CorpusFixture.Open(fixture);
    Assert.That(file, Does.Contain("@" + commit));
    this._entry = new(fixture, new("javascript", "node-es2022", "node", ""), []);
  }

  [When("^its source harness " + StepText.Quoted + " is run with " + StepText.Quoted + " in the sandbox$")]
  public void RunHarness(string harness, string toolchain) {
    this._entry = this._entry! with { Source = this._entry.Source with { Toolchain = toolchain, Harness = $"tests/fixtures/infra/ci/corpus/{harness}" } };
    var result = CorpusLayer.RunSource(this._entry);
    Assert.That(result.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", result.Diagnostics));
    this._output = Encoding.UTF8.GetString(result.Stdout.Span).ReplaceLineEndings("\n");
    log.Add(new CommandResult(result.ExitCode, this._output, Encoding.UTF8.GetString(result.Stderr.Span)));
  }

  [Then("^the last output line is " + StepText.Quoted + "$")]
  public void LastLine(string line) => Assert.That(this._output.TrimEnd('\n').Split('\n')[^1], Is.EqualTo(line));

  [Then("^the output contains a line with " + StepText.Quoted + ", " + StepText.Quoted + ", " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void ContainsLine(string algorithm, string verdict, string expected, string actual)
    => Assert.That(this._output.Split('\n').Select(line => line.Split('\t')), Has.Some.Matches<string[]>(fields => fields.Length == 5 && fields[0] == algorithm && fields[2] == verdict && fields[3] == expected && fields[4] == actual), this._output);

  /// <summary>Copies the corpus manifest, a lock of the fixture's files only and those files into the workspace, one byte of a file changed.</summary>
  [Given("^the imported file " + StepText.Quoted + " with one byte changed$")]
  public void Tampered(string path) {
    var (fixture, files) = CorpusLayer.Fixture("cipher.checksum.adler32");
    var corpus = CorpusManifest.Load(Path.Combine(Root, CorpusManifest.RepositoryPath));
    var repository = corpus.Repository(fixture.Repository)!;
    workspace.Copy(Path.Combine(Root, CorpusManifest.RepositoryPath), CorpusManifest.RepositoryPath);
    var lockFile = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, CorpusLock.RepositoryPath)))!.AsObject();
    var kept = lockFile["files"]!.AsArray().Where(entry => (string?)entry!["repository"] == repository.Name && (string?)entry["commit"] == repository.Commit && files.ContainsKey((string)entry["path"]!)).Select(entry => entry!.DeepClone()).ToArray();
    lockFile["files"] = new JsonArray(kept);
    Directory.CreateDirectory(workspace.Resolve(Path.GetDirectoryName(CorpusLock.RepositoryPath)!));
    File.WriteAllText(workspace.Resolve(CorpusLock.RepositoryPath), lockFile.ToJsonString());
    foreach (var (file, bytes) in files) {
      var target = CorpusImporter.FilePath(workspace.Path, repository.Name, repository.Commit, file);
      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      var content = bytes.ToArray();
      if (file == path)
        content[0] ^= 0x01;
      File.WriteAllBytes(target, content);
    }
  }

  /// <summary>In the job, the test step comes after the verification and runs only when every step before it passed.</summary>
  [Then("^the test step is not reached$")]
  public void TestStepNotReached() {
    var workflow = WorkflowFile.Load(Path.Combine(Root, WorkflowFile.RepositoryPath), WorkflowFile.RepositoryPath);
    var steps = workflow.Job("layer-corpus")!.Steps.ToList();
    var verify = steps.FindIndex(step => step.IsNamed("corpus verify"));
    var test = steps.FindIndex(step => step.IsNamed("test"));
    Assert.That(verify, Is.GreaterThanOrEqualTo(0).And.LessThan(test));
    var text = File.ReadAllText(Path.Combine(Root, WorkflowFile.RepositoryPath));
    var job = text[text.IndexOf("\n  layer-corpus:", StringComparison.Ordinal)..];
    job = job[..job.IndexOf("\n  # The Kotlin/Java layer", StringComparison.Ordinal)];
    var always = job.Split("\n      - ").Skip(1).Where(step => step.Split('\n').Any(line => line.Trim() == "if: always()")).Select(step => step.Split('\n')[0].Trim());
    Assert.That(always, Is.EqualTo(new[] { "name: describe run", "uses: actions/upload-artifact@v4" }), "only the run's description and the upload run after a failed step");
  }

  [Given(@"^a matrix entry whose harness prints ""Demo\\t0\\tfail\\t01\\t02"" and ""1 vectors, 1 failed"" and exits with 1$")]
  public void FailingHarness() => this._entry = Entry("harness/fails.mjs", Fake("ok"));

  [Given(@"^a matrix entry whose harness prints ""0 vectors, 0 failed"" and exits with 0$")]
  public void EmptyHarness() => this._entry = Entry("harness/none.mjs");

  [Given("^a matrix entry with the pair " + StepText.Quoted + " whose translation exits with 4 and writes no manifest$")]
  public void PairExitingWithFour(string pair) {
    Assert.That(pair, Is.EqualTo(CorpusLayer.FakePair));
    this._entry = Entry("run-cipher-vectors.mjs", Fake("exit4"));
  }

  /// <summary>Runs the entry as the matrix tests do: its source, and its pairs only when the source passes.</summary>
  [When("^the corpus matrix tests run$")]
  public void MatrixTestsRun() {
    this._sourceFailure = CorpusLayer.SourceFailure(CorpusLayer.RunSource(this._entry!));
    if (this._sourceFailure is not null)
      return;

    foreach (var pair in this._entry!.Pairs)
      this._pairFailure ??= CorpusLayer.CheckPair(this._entry, pair, workspace.Resolve("pair"), output => {
        ++this._translations;
        return CorpusLayer.Translate(this._entry, pair, "adler.js", output);
      });
  }

  [Then("^the test for that entry fails with " + StepText.Quoted + "$")]
  public void EntryFails(string failure) => Assert.That(this._sourceFailure, Is.EqualTo(failure));

  [Then("^no pair of that entry is attempted$")]
  public void NoPairAttempted() => Assert.That((this._entry!.Pairs.Count, this._translations), Is.EqualTo((1, 0)));

  [Then("^the test for that pair fails with " + StepText.Quoted + "$")]
  public void PairFails(string failure) {
    Assert.That(this._sourceFailure, Is.Null);
    Assert.That(this._pairFailure, Is.EqualTo(failure));
  }

  [Then("^no gate evidence is recorded for that pair$")]
  public void NoGates() => Assert.That(Directory.Exists(workspace.Resolve(Path.Combine("pair", "gates"))), Is.False);

  /// <summary>Builds an audit tree in the workspace: the passing tree of the core layer's audit, the corpus manifest and the matrix file.</summary>
  [Given("^the matrix file " + StepText.Quoted + " naming fixture " + StepText.Quoted + "$")]
  public void MatrixFile(string file, string fixture) {
    var tree = Path.Combine(Root, "tests", "fixtures", "infra", "ci", "core", "audit-ok");
    foreach (var path in Directory.EnumerateFiles(tree, "*", SearchOption.AllDirectories))
      workspace.Copy(path, Path.GetRelativePath(tree, path));
    workspace.Copy(Path.Combine(Root, CorpusManifest.RepositoryPath), CorpusManifest.RepositoryPath);
    var matrix = Path.Combine(Root, "tests", "fixtures", "infra", "ci", "corpus", file);
    Assert.That(File.ReadAllText(matrix), Does.Contain($"fixture: {fixture}"));
    workspace.Copy(matrix, CorpusMatrix.RepositoryPath);
  }

  private static CorpusMatrixEntry Entry(string harness, params CorpusMatrixPair[] pairs)
    => new("cipher.checksum.adler32", new("javascript", "node-es2022", "node", $"tests/fixtures/infra/ci/corpus/{harness}"), pairs);

  private static CorpusMatrixPair Fake(string kind) => new(CorpusLayer.FakePair, kind, ["adler32"], "INFRA-CI-CORPUS");

}
