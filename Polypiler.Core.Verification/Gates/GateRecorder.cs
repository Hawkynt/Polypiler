using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Core.Verification.Gates;

/// <summary>
/// Writes gate records: the run that produced a piece of evidence records it with one call, which
/// replaces the entry of the same fixture and state in the pair's file. Recording the same evidence
/// again leaves the file's bytes as they are. Records of one directory are written one at a time
/// within a process; two processes must not record the same pair at once.
/// </summary>
public sealed partial class GateRecorder {

  /// <summary>The environment variable whose value, when set, is the commit a recorder names by default.</summary>
  public const string CommitVariable = "GITHUB_SHA";

  /// <summary>The commit named when nothing says which it is.</summary>
  public const string UnknownCommit = "unknown";

  private static readonly ConcurrentDictionary<string, object> _locks = new(StringComparer.Ordinal);

  /// <summary>A recorder that names the commit of <see cref="CommitVariable"/>, or <see cref="UnknownCommit"/>.</summary>
  /// <param name="directory">The gate directory, for example <c>artifacts/gates</c>; it is created on the first record.</param>
  public GateRecorder(string directory)
    : this(directory, Environment.GetEnvironmentVariable(CommitVariable) is { Length: > 0 } commit ? commit : UnknownCommit) { }

  /// <summary>A recorder that names a commit.</summary>
  /// <param name="directory">The gate directory, for example <c>artifacts/gates</c>; it is created on the first record.</param>
  /// <param name="commit">The commit the evidence is produced at.</param>
  /// <exception cref="ArgumentException">The directory or the commit is empty.</exception>
  public GateRecorder(string directory, string commit) {
    ArgumentException.ThrowIfNullOrEmpty(directory);
    ArgumentException.ThrowIfNullOrEmpty(commit);
    this.Directory = Path.GetFullPath(directory);
    this.Commit = commit;
  }

  /// <summary>The gate directory, as a full path.</summary>
  public string Directory { get; }

  /// <summary>The directory the evidence paths are relative to: the one above <see cref="Directory"/>.</summary>
  public string Root => Path.GetDirectoryName(this.Directory)!;

  /// <summary>The commit the records name.</summary>
  public string Commit { get; }

  /// <summary>The file of a pair's record.</summary>
  /// <param name="pair">The pair.</param>
  /// <returns>The full path.</returns>
  public string PathOf(PairKey pair) {
    ArgumentNullException.ThrowIfNull(pair);
    return Path.Combine(this.Directory, pair.FileName);
  }

  /// <summary>The evidence a file gives for a state: its kind by the table, its hash and its path below <see cref="Root"/>.</summary>
  /// <param name="state">The state.</param>
  /// <param name="file">The file, which must lie below <see cref="Root"/>.</param>
  /// <returns>The evidence.</returns>
  /// <exception cref="ArgumentException">The state is <see cref="GateState.Planned"/>, or the file is not below <see cref="Root"/>.</exception>
  /// <exception cref="IOException">The file cannot be read.</exception>
  public GateEvidence Evidence(GateState state, string file) {
    ArgumentNullException.ThrowIfNull(file);
    var relative = Path.GetRelativePath(this.Root, Path.GetFullPath(file));
    if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
      throw new ArgumentException($"'{file}' is not below '{this.Root}'", nameof(file));

    return new(state, Kind(state), ManifestWriter.PortablePath(relative), ManifestWriter.Sha256(File.ReadAllBytes(file)));
  }

  /// <summary>Records one piece of evidence of a fixture, replacing the fixture's entry for the same state.</summary>
  /// <param name="pair">The pair.</param>
  /// <param name="fixtureId">The fixture.</param>
  /// <param name="evidence">The evidence.</param>
  /// <exception cref="ArgumentException">The fixture is empty, or the evidence is of the wrong kind, has no valid hash or a path that leaves <see cref="Root"/>.</exception>
  /// <exception cref="InvalidDataException">The pair's file exists but is no gate record of the pair.</exception>
  public void Record(PairKey pair, string fixtureId, GateEvidence evidence) {
    ArgumentNullException.ThrowIfNull(pair);
    ArgumentException.ThrowIfNullOrEmpty(fixtureId);
    ArgumentNullException.ThrowIfNull(evidence);
    Require(evidence);

    this.Update(pair, fixtures => {
      var index = fixtures.FindIndex(fixture => fixture.FixtureId == fixtureId);
      List<GateEvidence> others = index < 0 ? [] : fixtures[index].Evidence.Where(entry => entry.State != evidence.State).ToList();
      if (index >= 0)
        fixtures.RemoveAt(index);

      fixtures.Add(new(fixtureId, [.. others, evidence]));
    });
  }

  /// <summary>
  /// Records the run of a corpus (#4575): what every entry reached, and which ones were refused. An
  /// entry of an earlier run at the same commit stays unless this run holds it too, so that a corpus can
  /// be run in parts; a record of another commit, or of single fixtures, is replaced whole.
  /// </summary>
  /// <param name="pair">The pair.</param>
  /// <param name="entries">The entries with evidence.</param>
  /// <param name="refused">The entries without any.</param>
  /// <exception cref="ArgumentException">The run is empty, an entry is given twice, or its evidence is empty, given twice for a state, of the wrong kind, without a valid hash or with a path that leaves <see cref="Root"/>.</exception>
  /// <exception cref="InvalidDataException">The pair's file exists but is no gate record of the pair.</exception>
  public void RecordRun(PairKey pair, IReadOnlyList<FixtureGate> entries, IReadOnlyList<RefusedEntry> refused) {
    ArgumentNullException.ThrowIfNull(pair);
    ArgumentNullException.ThrowIfNull(entries);
    ArgumentNullException.ThrowIfNull(refused);
    List<string> ids = [.. entries.Select(entry => entry.FixtureId), .. refused.Select(entry => entry.FixtureId)];
    if (ids.Count == 0)
      throw new ArgumentException("a corpus run without an entry shows nothing", nameof(entries));
    if (ids.GroupBy(id => id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
      throw new ArgumentException($"the entry '{twice.Key}' is given {twice.Count()} times", nameof(entries));
    if (refused.FirstOrDefault(entry => string.IsNullOrEmpty(entry.Reason)) is { } silent)
      throw new ArgumentException($"the entry '{silent.FixtureId}' is refused without a reason", nameof(refused));
    foreach (var entry in entries) {
      if (entry.Evidence.Count == 0 || entry.Evidence.DistinctBy(evidence => evidence.State).Count() != entry.Evidence.Count)
        throw new ArgumentException($"the entry '{entry.FixtureId}' needs evidence, one piece per state", nameof(entries));
      foreach (var evidence in entry.Evidence)
        Require(evidence);
    }

    var path = this.PathOf(pair);
    lock (_locks.GetOrAdd(path, _ => new())) {
      List<FixtureGate> recorded = [.. entries];
      List<RefusedEntry> unrecorded = [.. refused];
      if (File.Exists(path)) {
        var (commit, fixtures, earlier) = Content(path, pair, GateRecordFile.Read(path));
        if (earlier is not null && commit == this.Commit) {
          recorded.AddRange(fixtures.Where(fixture => !ids.Contains(fixture.FixtureId)));
          unrecorded.AddRange(earlier.Where(entry => !ids.Contains(entry.FixtureId)));
        }
      }

      System.IO.Directory.CreateDirectory(this.Directory);
      GateRecordFile.Write(path, GateRecordFile.Serialize(pair, this.Commit, recorded, unrecorded));
    }
  }

  /// <summary>Removes every entry of a fixture, so that a new run can record its chain from the start.</summary>
  /// <param name="pair">The pair.</param>
  /// <param name="fixtureId">The fixture.</param>
  /// <exception cref="InvalidDataException">The pair's file exists but is no gate record of the pair.</exception>
  public void Forget(PairKey pair, string fixtureId) {
    ArgumentNullException.ThrowIfNull(pair);
    ArgumentException.ThrowIfNullOrEmpty(fixtureId);
    this.Update(pair, fixtures => fixtures.RemoveAll(fixture => fixture.FixtureId == fixtureId));
  }

  /// <summary>Whether a recorded path names a file below the artifacts directory: relative, with <c>/</c>, without <c>.</c> or <c>..</c> parts.</summary>
  /// <param name="path">The path as the record holds it.</param>
  /// <returns>Whether it does.</returns>
  internal static bool IsBelowRoot(string? path)
    => path is { Length: > 0 } && !path.Contains('\\') && !path.Contains(':') && !path.StartsWith('/')
       && path.Split('/').All(part => part.Length > 0 && part != "." && part != "..");

  /// <summary>Refuses evidence of the wrong kind, without a valid hash or with a path that leaves <see cref="Root"/>.</summary>
  private static void Require(GateEvidence evidence) {
    if (evidence.Kind != Kind(evidence.State))
      throw new ArgumentException($"evidence kind '{evidence.Kind}' is not accepted for '{GateStates.Name(evidence.State)}'", nameof(evidence));
    if (evidence.Sha256 is null || !Sha256().IsMatch(evidence.Sha256))
      throw new ArgumentException($"'{evidence.Sha256}' is no SHA-256 of 64 lower-case hexadecimal digits", nameof(evidence));
    if (!IsBelowRoot(evidence.Path))
      throw new ArgumentException($"'{evidence.Path}' is no relative path below the artifacts directory", nameof(evidence));
  }

  private static string Kind(GateState state) {
    try {
      return GateStates.KindOf(state);
    } catch (ArgumentOutOfRangeException exception) {
      throw new ArgumentException($"'{state}' takes no evidence", nameof(state), exception);
    }
  }

  private void Update(PairKey pair, Action<List<FixtureGate>> change) {
    var path = this.PathOf(pair);
    lock (_locks.GetOrAdd(path, _ => new())) {
      var before = File.Exists(path) ? GateRecordFile.Read(path) : null;
      var (_, fixtures, refused) = before is null ? ("", [], null) : Content(path, pair, before);
      change(fixtures);
      var after = GateRecordFile.Serialize(pair, this.Commit, fixtures, refused);
      if (after == before || (before is null && fixtures.Count == 0))
        return;

      System.IO.Directory.CreateDirectory(this.Directory);
      GateRecordFile.Write(path, after);
    }
  }

  /// <summary>What a record holds: its commit, its fixtures and, where it is of a corpus run, the refused entries.</summary>
  private static (string Commit, List<FixtureGate> Fixtures, IReadOnlyList<RefusedEntry>? Refused) Content(string path, PairKey pair, string text) {
    var record = GateRecordFile.Parse(text, out var errors) ?? throw new InvalidDataException($"'{path}' is no gate record: {string.Join("; ", errors)}");
    if (record.Pair != pair)
      throw new InvalidDataException($"'{path}' records {record.Pair}, not {pair}");

    return (record.Commit, [.. record.Fixtures.Select(fixture => new FixtureGate(fixture.Fixture, [.. fixture.Evidence.Select(evidence => GateStates.TryParse(evidence.State, out var state)
      ? new GateEvidence(state, evidence.Kind, evidence.Path, evidence.Sha256)
      : throw new InvalidDataException($"'{path}': fixture '{fixture.Fixture}' has the unknown state '{evidence.State}'"))]))], record.Refused);
  }

  [GeneratedRegex("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
  private static partial Regex Sha256();

}
