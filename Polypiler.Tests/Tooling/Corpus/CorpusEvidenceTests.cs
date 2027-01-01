using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Gates;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Tests.Verification.Gates;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Corpus;

/// <summary>
/// The evidence of corpus runs (#4575): the state each stage of a result supports, the pair a run is of,
/// the manifest with what the harness ran, and the command lines and translations that are refused. The
/// translations are the manifest and the IR of the gate fixtures; the real ones run in
/// <c>tests/features/infra/infra-corpus-evidence.feature</c>.
/// </summary>
[TestFixture]
public sealed class CorpusEvidenceTests {

  private const string Sha = "0123456789abcdef0123456789abcdef01234567";

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-corpus-evidence-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  private string Gates => Path.Combine(this._root, "corpus", "gates");

  private KatTranslation Translation(string entry, bool manifest = true, bool ir = true) {
    var sources = Path.Combine(this._root, "work", entry);
    Directory.CreateDirectory(sources);
    if (manifest)
      File.Copy(GateFixtures.PathOf("evidence/manifests/generated.json"), Path.Combine(sources, Manifest.FileName));
    if (ir)
      File.WriteAllText(Path.Combine(sources, "Mixer.cs.ir.txt"), "module Mixer\n");
    return new(sources, "translated\n");
  }

  private CorpusOutcome Outcome(string entry, KatStage stage, int passed = 0, params string[] failures)
    => new(entry, $"corpus csharp {entry}", new("javascript", stage, stage == KatStage.Ran ? null : "PLY1002: a reason", passed, failures) { Translation = stage == KatStage.Refused ? null : this.Translation(entry) });

  private PairKey Record(params CorpusOutcome[] outcomes)
    => new CorpusEvidence(new GateRecorder(this.Gates, Sha), "csharp", "net10.0", "the original", "dotnet").Record(new("javascript", "javascript", null), outcomes);

  private GateStore Store() {
    var problems = new DiagnosticBag();
    var store = GateStore.Load(this.Gates, problems);
    Assert.That(problems.Items.Select(problem => problem.Message), Is.Empty);
    return store;
  }

  /// <summary>Test design 3: passes, differs, compiled only, not built, translated only and refused.</summary>
  [Test]
  public void EveryStage_GivesTheStateItsEvidenceSupports() {
    var pair = this.Record(
      this.Outcome("passes", KatStage.Ran, 3),
      this.Outcome("differs", KatStage.Ran, 2, "Sum(00): expected 1, got 2"),
      this.Outcome("differs/always", KatStage.Ran, 0, "Sum(00): expected 1, got 2"),
      this.Outcome("never ran", KatStage.Ran, 0, "Sum(00): did not run", "Sum(01): did not run"),
      this.Outcome("not-built", KatStage.BuildFailed),
      this.Outcome("translated", KatStage.Translated),
      this.Outcome("refused", KatStage.Refused));
    var store = this.Store();
    Assert.That(store.FixturesOf(pair).Select(entry => (entry.FixtureId, entry.State)), Is.EquivalentTo(new[] {
      ("passes", GateState.Verified), ("differs", GateState.Executed), ("differs/always", GateState.Executed), ("never ran", GateState.Compiled),
      ("not-built", GateState.Emitted), ("translated", GateState.Emitted)
    }));
    Assert.That(store.RefusedOf(pair), Is.EqualTo(new RefusedEntry[] { new("refused", "PLY1002: a reason") }));
    Assert.That((store.StateOf(pair), store.CommitOf(pair)), Is.EqualTo((GateState.Verified, Sha)));

    // The manifest of the run is the evidence of both its states, compiled and executed.
    var ran = store.ManifestsOf(pair).First(manifest => manifest.Verification is { Failed: 1, Passed: 2 });
    Assert.That((ran.Verification!.Oracle, ran.Verification.Producer, ran.Verification.Total, ran.Execution!.Command), Is.EqualTo(("the original", "dotnet", 3L, "corpus csharp differs")));
  }

  /// <summary>A profile as a manifest writes it becomes a part of a pair's name.</summary>
  [Test]
  public void ThePair_HasTheProfileOfTheManifest()
    => Assert.That(this.Record(this.Outcome("a", KatStage.Refused), this.Outcome("b", KatStage.Ran, 1)), Is.EqualTo(new PairKey("csharp", "javascript", "net10.0", "es2022-esm")));

  [TestCase(null, "default")]
  [TestCase("vbnet/vb16.9", "vbnet-vb16.9")]
  public void ARunThatWasRefusedWhole_HasTheProfileItAskedFor(string? asked, string profile) {
    var evidence = new CorpusEvidence(new GateRecorder(this.Gates, Sha), "csharp", "net10.0", "the original", "dotnet");
    var pair = evidence.Record(new("t", "visualbasic", asked), [this.Outcome("a", KatStage.Refused), new("b", "", new("t", KatStage.Refused, null, 0, []))]);
    Assert.That(pair.TargetProfile, Is.EqualTo(profile));
    Assert.That((this.Store().StateOf(pair), this.Store().RefusedOf(pair)![1].Reason), Is.EqualTo((GateState.Planned, "no reason given")));
  }

  /// <summary>An entry run again leaves nothing of its last run behind.</summary>
  [Test]
  public void EvidenceOfAnEarlierRun_IsReplaced() {
    this.Record(this.Outcome("a", KatStage.Ran, 1));
    Directory.Delete(Path.Combine(this._root, "work"), true);
    var pair = this.Record(this.Outcome("a", KatStage.BuildFailed));
    Assert.That(this.Store().StateOf(pair), Is.EqualTo(GateState.Emitted));
    Assert.That(Directory.GetDirectories(Path.Combine(this._root, "corpus", "evidence", "csharp--javascript--net10.0--es2022-esm", "a")).Select(Path.GetFileName), Is.EqualTo(new[] { "emitted" }));
  }

  /// <summary>Test design 4: a result without what proves it is refused by name.</summary>
  [Test]
  public void ATranslationWithoutItsManifestOrIr_IsRefused() {
    void Refused(KatTranslation? translation, string reason) => Assert.That(
      () => this.Record(new CorpusOutcome("a", "c", new("javascript", KatStage.Ran, null, 1, []) { Translation = translation })), Throws.TypeOf<CorpusException>().With.Message.Contains(reason));

    Refused(null, "entry 'a': the translation to javascript left no valid manifest");
    Refused(this.Translation("x", manifest: false), "left no valid manifest");
    Refused(this.Translation("y", ir: false), "entry 'a': the translation to javascript left no IR");
    var damaged = this.Translation("z");
    File.WriteAllText(Path.Combine(damaged.Sources, Manifest.FileName), "{}");
    Refused(damaged, "left no valid manifest: ");
  }

  [Test]
  public void ADamagedRecord_StopsTheRun() {
    var pair = this.Record(this.Outcome("a", KatStage.Refused));
    File.WriteAllText(Path.Combine(this.Gates, pair.FileName), "{}");
    Assert.That(() => this.Record(this.Outcome("b", KatStage.Refused)), Throws.TypeOf<CorpusException>().With.Message.Contains("no gate record"));
  }

  [TestCase(null, null, null, false, null)]
  [TestCase(null, Sha, null, false, "'--commit' names the commit of the records of '--gates'")]
  [TestCase("g", null, null, false, "'--gates' needs the commit the run is of")]
  [TestCase("g", "abc", Sha, false, "'--gates' needs the commit the run is of")]
  [TestCase("", Sha, null, false, "'--gates' needs a directory")]
  [TestCase("g", null, Sha, true, null)]
  [TestCase("g", Sha, "other", true, null)]
  public void TheRecorder_IsAskedForWithADirectoryAndACommit(string? gates, string? commit, string? environment, bool recorded, string? problem) {
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    if (gates is not null)
      options[CorpusEvidence.Gates] = gates;
    if (commit is not null)
      options[CorpusEvidence.Commit] = commit;
    var recorder = CorpusEvidence.Recorder(options, environment, out var reason);
    Assert.That(recorder?.Commit, Is.EqualTo(recorded ? Sha : null));
    Assert.That(reason, problem is null ? Is.Null : Does.StartWith(problem));
  }

}

/// <summary>A runner whose translations leave the manifest and the IR of the gate fixtures behind, as the real ones leave theirs.</summary>
/// <param name="inner">Answers every command.</param>
internal sealed class EvidenceLeavingRunner(IProcessRunner inner) : IProcessRunner {

  /// <inheritdoc />
  public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
    var result = inner.Run(argv, timeout);
    if (!argv.Contains("translate"))
      return result;

    Assert.That(argv, Does.Contain(KatTranslation.KeepIr));
    var output = argv[argv.ToList().IndexOf("--output") + 1];
    Directory.CreateDirectory(output);
    File.Copy(GateFixtures.PathOf("evidence/manifests/generated.json"), Path.Combine(output, Manifest.FileName), true);
    File.WriteAllText(Path.Combine(output, "a.ir.txt"), "module a\n");
    return result;
  }

}
