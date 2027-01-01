using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-corpus-evidence.feature</c> (#4575): <c>corpus csharp --gates</c>
/// on the mini corpus with the real polypiler, <c>dotnet</c> and <c>go</c>, and <c>report capabilities</c> on
/// the records it wrote and the repository's <c>spec/</c>. The run that has to fail a vector is a real
/// translation whose program is answered for: every result it gives is wrong.
/// </summary>
[Binding, Scope(Feature = "Corpora are evidence")]
public sealed class CorpusEvidenceSteps(ScenarioWorkspace workspace) {

  private const string Ran = "0123456789abcdef0123456789abcdef01234567";

  private const string Gates = "corpus/gates";

  private CapabilityPair? _pair;
  private (int ExitCode, string Error) _report;

  /// <summary>Answers a perl program with a wrong result for every case, and runs everything else.</summary>
  private sealed class WrongPerl : IProcessRunner {

    private readonly ProcessRunner _real = new();

    /// <inheritdoc />
    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (argv.FirstOrDefault(argument => argument.EndsWith("driver.pl", StringComparison.Ordinal)) is not { } driver)
        return this._real.Run(argv, timeout);

      var folder = Path.GetDirectoryName(driver)!;
      File.WriteAllLines(Path.Combine(folder, CSharpCorpusDriver.Results), File.ReadLines(Path.Combine(folder, CSharpCorpusDriver.Cases)).Select(_ => "wrong"));
      return new(0, "", "", false);
    }

  }

  private void Check(IProcessRunner runner, string entries, string target, params string[] more) {
    CSharpMiniCorpus.Create(workspace.Path);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = new CSharpCorpusCommand(runner, workspace.Path).Run(
      [.. entries.Split(' '), "--targets", target, "--polypiler", CSharpCorpusSteps.Polypiler()[^1], CorpusEvidence.Gates, workspace.Resolve(Gates), CorpusEvidence.Commit, Ran, .. more], output, error);
    Assert.That(exitCode, Is.Zero, output + error.ToString());
  }

  /// <summary>Runs entries that have to pass.</summary>
  [Given("^a corpus run in which the entries " + StepText.Quoted + " from csharp to ([a-z]+) pass all their vectors$")]
  public void Passes(string entries, string target) => this.Check(new ProcessRunner(), entries, target, "--require", target);

  /// <summary>Runs entries of which some are refused.</summary>
  [Given("^a corpus run in which the entries " + StepText.Quoted + " from csharp to ([a-z]+) pass or are refused$")]
  public void PassesOrIsRefused(string entries, string target) => this.Check(new ProcessRunner(), entries, target);

  /// <summary>Runs an entry whose program gives wrong results.</summary>
  [Given("^a corpus run in which the only entry " + StepText.Quoted + " from csharp to (perl) fails a vector$")]
  public void Fails(string entry, string target) => this.Check(new WrongPerl(), entry, target);

  private void Report(string commit) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = ReportCapabilitiesCommand.Run(["--gates", Gates, "--spec", Path.Combine(PrototypeFixture.RepositoryRoot, "spec"), "--commit", commit], output, error, workspace.Path, null);
    this._report = (exitCode, error.ToString());
  }

  /// <summary>Builds the report of the commit the corpus ran at.</summary>
  [When("^the capability report is built$")]
  public void Build() {
    this.Report(Ran);
    Assert.That(this._report, Is.EqualTo((Program.Success, "")));
  }

  /// <summary>Builds the report of another commit.</summary>
  [When("^the capability report is built at another commit$")]
  public void BuildElsewhere() => this.Report(new('1', 40));

  private CapabilityPair? Find(string from, string to) {
    using var file = File.OpenRead(workspace.Resolve("docs/capabilities.json"));
    return CapabilityReport.Load(file).Pairs.SingleOrDefault(pair => pair.From == from && pair.To == to && pair.Corpus is not null);
  }

  /// <summary>The state and the fixtures of the pair the corpus was run through.</summary>
  [Then("^the pair ([a-z]+) to ([a-z]+) is " + StepText.Quoted + @" with (\d+) fixtures?$")]
  public void PairIs(string from, string to, string state, int fixtures) {
    this._pair = this.Find(from, to);
    Assert.That((GateStates.Name(this._pair!.State), this._pair.Fixtures), Is.EqualTo((state, fixtures)));
  }

  /// <summary>The counts beside the state.</summary>
  [Then(@"^its corpus counts are (\d+) entries, (\d+) passed and (\d+) refused$")]
  public void Counts(int entries, int passed, int refused) => Assert.That(this._pair!.Corpus, Is.EqualTo(new CapabilityCorpus(entries, passed, refused)));

  /// <summary>A file of the workspace holds a text.</summary>
  [Then("^" + StepText.Quoted + " shows " + StepText.Quoted + "$")]
  public void Shows(string file, string text) => Assert.That(File.ReadAllText(workspace.Resolve(file)), Does.Contain(text));

  /// <summary>The report names what it refuses.</summary>
  [Then("^the report is refused with " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void Refused(string code, string reason) {
    Assert.That(this._report.ExitCode, Is.EqualTo(Program.Failure));
    Assert.That(this._report.Error, Does.Contain(code).And.Contain(reason));
  }

  /// <summary>Nothing of a refused run is in the report.</summary>
  [Then("^the report has no pair ([a-z]+) to ([a-z]+)$")]
  public void HasNoPair(string from, string to) {
    var file = workspace.Resolve("docs/capabilities.json");
    Assert.That(File.Exists(file) ? this.Find(from, to) : null, Is.Null);
  }

}
