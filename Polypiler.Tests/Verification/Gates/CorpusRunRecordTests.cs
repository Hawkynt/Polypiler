using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Gates;

namespace Polypiler.Tests.Verification.Gates;

/// <summary>
/// The record of a corpus run (#4575): <see cref="GateRecorder.RecordRun"/> and what
/// <see cref="GateStore"/> makes of it - the state of the entry that got furthest, the refused entries by
/// name, a run in parts, and every run and record that is refused.
/// </summary>
[TestFixture]
public sealed class CorpusRunRecordTests {

  private static readonly PairKey _pair = new("csharp", "go", "net10.0", "go1.27");

  private static FixtureGate Entry(GateRecorder recorder, string id, GateState last)
    => new(id, [.. GateStates.Evidenced.Where(state => state <= last && !GateStates.IsOptional(state)).Select(state => recorder.Evidence(state, Path.Combine(recorder.Root, GateFixtures.EvidenceOf(state))))]);

  /// <summary>Test design 2 and 3: none, one and every entry passes; passes, differs, compiled only and refused are a state each.</summary>
  [TestCase(new[] { GateState.Verified }, 0, GateState.Verified)]
  [TestCase(new[] { GateState.Verified, GateState.Verified }, 0, GateState.Verified)]
  [TestCase(new[] { GateState.Executed, GateState.Verified, GateState.Emitted }, 2, GateState.Verified)]
  [TestCase(new[] { GateState.Executed }, 1, GateState.Executed)]
  [TestCase(new[] { GateState.Compiled }, 1, GateState.Compiled)]
  [TestCase(new GateState[0], 1, GateState.Planned)]
  public void TheEntryThatGotFurthest_GivesTheState(GateState[] reached, int refused, GateState expected) {
    using var artifacts = new TemporaryArtifacts();
    var recorder = artifacts.Recorder();
    recorder.RecordRun(_pair, [.. reached.Select((state, index) => Entry(recorder, $"e{index}", state))], [.. Enumerable.Range(0, refused).Select(index => new RefusedEntry($"r{index}", "PLY1002: a reason"))]);
    var (store, diagnostics) = GateFixtures.Load(artifacts.Gates);
    Assert.That(diagnostics, Is.Empty);
    Assert.That(store.StateOf(_pair), Is.EqualTo(expected));
    Assert.That(store.FixturesOf(_pair).Select(entry => entry.State), Is.EqualTo(reached));
    Assert.That(store.RefusedOf(_pair), Has.Count.EqualTo(refused).And.All.Property(nameof(RefusedEntry.Reason)).EqualTo("PLY1002: a reason"));
  }

  [Test]
  public void ARecordOfSingleFixtures_IsOfNoCorpusRun_AndItsLowestFixtureDecides() {
    using var artifacts = new TemporaryArtifacts();
    var recorder = artifacts.Recorder();
    foreach (var fixture in new[] { Entry(recorder, "a", GateState.Verified), Entry(recorder, "b", GateState.Emitted) })
      foreach (var evidence in fixture.Evidence)
        recorder.Record(_pair, fixture.FixtureId, evidence);
    var (store, _) = GateFixtures.Load(artifacts.Gates);
    Assert.That((store.RefusedOf(_pair), store.StateOf(_pair)), Is.EqualTo(((object?)null, GateState.Emitted)));
    Assert.That(File.ReadAllText(recorder.PathOf(_pair)), Does.Not.Contain("refused"));
  }

  /// <summary>A corpus run in parts is one record; an entry run again has its newest result, whichever list it moves to.</summary>
  [Test]
  public void ARunInParts_IsOneRecord() {
    using var artifacts = new TemporaryArtifacts();
    var recorder = artifacts.Recorder();
    recorder.RecordRun(_pair, [Entry(recorder, "a", GateState.Verified), Entry(recorder, "b", GateState.Verified)], [new("c", "old"), new("d", "kept")]);
    recorder.RecordRun(_pair, [Entry(recorder, "c", GateState.Executed)], [new("b", "new")]);
    var (store, diagnostics) = GateFixtures.Load(artifacts.Gates);
    Assert.That(diagnostics, Is.Empty);
    Assert.That(store.FixturesOf(_pair).Select(entry => (entry.FixtureId, entry.State)), Is.EqualTo(new[] { ("a", GateState.Verified), ("c", GateState.Executed) }));
    Assert.That(store.RefusedOf(_pair), Is.EqualTo(new RefusedEntry[] { new("b", "new"), new("d", "kept") }));
  }

  [Test]
  public void ARunOfAnotherCommit_AndARecordOfSingleFixtures_AreReplacedWhole([Values] bool corpus) {
    using var artifacts = new TemporaryArtifacts();
    var earlier = new GateRecorder(artifacts.Gates, corpus ? "earlier" : "fixture");
    if (corpus)
      earlier.RecordRun(_pair, [Entry(earlier, "a", GateState.Verified)], [new("b", "old")]);
    else
      earlier.Record(_pair, "a", Entry(earlier, "a", GateState.Parsed).Evidence[0]);

    var recorder = artifacts.Recorder();
    recorder.RecordRun(_pair, [Entry(recorder, "c", GateState.Verified)], []);
    var (store, _) = GateFixtures.Load(artifacts.Gates);
    Assert.That((store.FixturesOf(_pair).Single().FixtureId, store.RefusedOf(_pair)!.Count, store.CommitOf(_pair)), Is.EqualTo(("c", 0, "fixture")));
  }

  /// <summary>A single fixture recorded into a corpus run, and one forgotten, leave its refused entries.</summary>
  [Test]
  public void AFixtureRecordedIntoARun_LeavesTheRefusedEntries() {
    using var artifacts = new TemporaryArtifacts();
    var recorder = artifacts.Recorder();
    recorder.RecordRun(_pair, [Entry(recorder, "a", GateState.Verified)], [new("b", "refused")]);
    recorder.Record(_pair, "c", Entry(recorder, "c", GateState.Parsed).Evidence[0]);
    recorder.Forget(_pair, "a");
    var (store, _) = GateFixtures.Load(artifacts.Gates);
    Assert.That((store.FixturesOf(_pair).Single().FixtureId, store.RefusedOf(_pair)!.Single().FixtureId), Is.EqualTo(("c", "b")));
  }

  [Test]
  public void ARunThatShowsNothing_OrContradictsItself_IsRefused() {
    using var artifacts = new TemporaryArtifacts();
    var recorder = artifacts.Recorder();
    var entry = Entry(recorder, "a", GateState.Verified);
    void Refused(FixtureGate[] entries, RefusedEntry[] refused, string reason)
      => Assert.That(() => recorder.RecordRun(_pair, entries, refused), Throws.ArgumentException.With.Message.Contains(reason));

    Refused([], [], "without an entry");
    Refused([entry, entry], [], "'a' is given 2 times");
    Refused([entry], [new("a", "x")], "'a' is given 2 times");
    Refused([], [new("a", "")], "'a' is refused without a reason");
    Refused([new("a", [])], [], "'a' needs evidence");
    Refused([new("a", [entry.Evidence[0], entry.Evidence[0]])], [], "one piece per state");
    Refused([new("a", [entry.Evidence[0] with { Kind = "manifest" }])], [], "evidence kind 'manifest'");
    Refused([new("a", [entry.Evidence[0] with { Sha256 = "00" }])], [], "no SHA-256");
    Refused([new("a", [entry.Evidence[0] with { Path = "../x" }])], [], "no relative path");
    Assert.That(Directory.GetFiles(artifacts.Gates), Is.Empty);
  }

  /// <summary>Test design 4: a damaged record is refused by name, and never written over.</summary>
  [Test]
  public void ADamagedRecord_IsRefusedByName() {
    using var artifacts = new TemporaryArtifacts();
    var recorder = artifacts.Recorder();
    recorder.RecordRun(_pair, [Entry(recorder, "a", GateState.Verified)], [new("b", "x"), new("c", "x")]);
    var file = recorder.PathOf(_pair);
    File.WriteAllText(file, File.ReadAllText(file).Replace("\"fixture\": \"c\"", "\"fixture\": \"b\"", StringComparison.Ordinal));
    Assert.That(GateFixtures.Load(artifacts.Gates).Diagnostics, Is.EqualTo(new[] { $"PLY0058 gate record '{file}': entry 'b' is refused 2 times" }));
    File.WriteAllText(file, File.ReadAllText(file).Replace("\"fixture\": \"b\"", "\"fixture\": \"a\"", StringComparison.Ordinal));
    var (store, diagnostics) = GateFixtures.Load(artifacts.Gates);
    Assert.That(diagnostics, Has.Some.EqualTo($"PLY0058 gate record '{file}': entry 'a' is refused and has evidence"));
    Assert.That((store.StateOf(_pair), store.RefusedOf(_pair)), Is.EqualTo((GateState.Planned, (object?)null)));

    File.WriteAllText(file, "{}");
    Assert.That(() => recorder.RecordRun(_pair, [Entry(recorder, "a", GateState.Verified)], []), Throws.TypeOf<InvalidDataException>().With.Message.Contains("no gate record"));
    Assert.That(File.ReadAllText(file), Is.EqualTo("{}"));
  }

}
