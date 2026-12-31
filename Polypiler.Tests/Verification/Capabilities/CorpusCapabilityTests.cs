using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Tests.Verification.Gates;
using Polypiler.Tooling.Report;

namespace Polypiler.Tests.Verification.Capabilities;

/// <summary>
/// Corpus runs in the capability report (#4575): the counts beside the state in every form the report
/// takes, a target no document specifies, and a run of another commit, which does not count.
/// </summary>
[TestFixture]
public sealed class CorpusCapabilityTests {

  private static readonly PairKey _go = new("csharp", "go", "net10", "go1.27");

  private static void Run(CapabilityWorkspace workspace, PairKey pair, GateState[] reached, int refused, string commit = CapabilityWorkspace.Commit) {
    var recorder = new GateRecorder(workspace.Gates, commit);
    recorder.RecordRun(pair,
      [.. reached.Select((last, index) => new FixtureGate($"e{index}", [.. GateStates.Evidenced.Where(state => state <= last && !GateStates.IsOptional(state)).Select(state => recorder.Evidence(state, Path.Combine(recorder.Root, GateFixtures.EvidenceOf(state))))]))],
      [.. Enumerable.Range(0, refused).Select(index => new RefusedEntry($"r{index}", "a reason"))]);
  }

  private static string Text(CapabilityReport report, bool json) {
    using var writer = new StringWriter();
    if (json)
      report.WriteJson(writer);
    else
      report.WriteMarkdown(writer);
    return writer.ToString();
  }

  /// <summary>Test design 1: states and counts as recorded, on a target of the specification and on one without a document.</summary>
  [Test]
  public void ARun_IsReportedWithItsCounts() {
    using var workspace = new CapabilityWorkspace("one-verified");
    Run(workspace, CapabilityWorkspace.CSharpToJavaScript, [GateState.Verified, GateState.Executed], 1);
    Run(workspace, _go, [GateState.Verified], 0);
    var (report, diagnostics) = workspace.Build();
    Assert.That(diagnostics, Is.Empty);
    Assert.That((report.Pairs.Count, report.GateRecords), Is.EqualTo((5, 2)));
    var script = report.Find("csharp", "net10", "javascript", "node-es2022")!;
    Assert.That((script.State, script.Fixtures, script.Corpus), Is.EqualTo((GateState.Verified, 2, new CapabilityCorpus(3, 1, 1))));
    var go = report.Find("csharp", "net10", "go", "go1.27")!;
    Assert.That((go.State, go.Fixtures, go.Corpus), Is.EqualTo((GateState.Verified, 1, new CapabilityCorpus(1, 1, 0))));
    Assert.That(go.Limitations, Is.EqualTo(script.Limitations).And.Not.Empty);

    var markdown = Text(report, false);
    Assert.That(markdown, Does.Contain("verified (native, tested): 1 of 3 entries pass, 1 refused |").And.Contain("verified (native, tested): 1 of 1 entry passes |").And.Contain("never that everything of the language works"));
    Assert.That(CapabilityMatrixHtml.Render(CapabilityMatrixModel.Build(report)), Does.Contain(">verified: 1 of 3 entries pass, 1 refused</td>"));
  }

  [Test]
  public void TheJson_IsReadAsItWasWritten() {
    using var workspace = new CapabilityWorkspace("one-verified");
    Run(workspace, _go, [GateState.Verified], 2);
    var text = Text(workspace.Build().Report, true);
    var read = CapabilityReport.Load(new MemoryStream(Encoding.UTF8.GetBytes(text)));
    Assert.That(read.Find("csharp", "net10", "go", "go1.27")!.Corpus, Is.EqualTo(new CapabilityCorpus(3, 1, 2)));
    Assert.That(read.Find("csharp", "net10", "csharp", "net10")!.Corpus, Is.Null);
    Assert.That(Text(read, true), Is.EqualTo(text));
  }

  /// <summary>Test design 2: no entry passes, and the pair stays planned with its refusals counted.</summary>
  [Test]
  public void ARunInWhichEverythingWasRefused_IsPlanned() {
    using var workspace = new CapabilityWorkspace("one-verified");
    Run(workspace, _go, [], 2);
    var report = workspace.Build().Report;
    var go = report.Find("csharp", "net10", "go", "go1.27")!;
    Assert.That((go.State, go.Fixtures, go.Evidence, go.Corpus), Is.EqualTo((GateState.Planned, 0, (string?)null, new CapabilityCorpus(2, 0, 2))));
    Assert.That(Text(report, false), Does.Contain("| planned: 0 of 2 entries pass, 2 refused |"));
    Assert.That(CapabilityReport.Parse(Text(report, true), out _), Is.Not.Null);
  }

  /// <summary>Test design 4: a run of another commit is refused by name, on a target of the specification and on another.</summary>
  [Test]
  public void ARunOfAnotherCommit_DoesNotCount() {
    const string old = "1111111111111111111111111111111111111111";
    using var workspace = new CapabilityWorkspace("one-verified");
    Run(workspace, CapabilityWorkspace.CSharpToJavaScript, [GateState.Verified], 0, old);
    Run(workspace, _go, [GateState.Verified], 0, old);
    var (report, diagnostics) = workspace.Build();
    Assert.That(diagnostics, Is.EqualTo(new[] { _go, CapabilityWorkspace.CSharpToJavaScript }.Select(pair => $"PLY0058 gate record 'artifacts/gates/{pair.FileName}': the corpus ran at commit {old}, the report is of {CapabilityWorkspace.Commit}")));
    Assert.That((report.Pairs.Count, report.GateRecords), Is.EqualTo((4, 0)));
    Assert.That(report.Pairs.Select(pair => (pair.State, pair.Corpus)), Is.All.EqualTo((GateState.Planned, (CapabilityCorpus?)null)));
  }

  /// <summary>A source without a document has no limitations to show: its pair stays refused.</summary>
  [Test]
  public void ARunFromAnUnknownSource_IsNoRow() {
    using var workspace = new CapabilityWorkspace("one-verified");
    Run(workspace, new("cobol", "go", "85", "go1.27"), [GateState.Verified], 0);
    var (report, diagnostics) = workspace.Build();
    Assert.That(diagnostics.Single(), Does.StartWith("PLY0061").And.Contain("cobol--go--85--go1.27.json"));
    Assert.That(report.Pairs, Has.Count.EqualTo(4));
  }

}
