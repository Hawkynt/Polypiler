using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core;
using Polypiler.Core.Verification.Gates;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Tooling.Cipher;

namespace Polypiler.Tooling.Corpus;

/// <summary>What one entry of a corpus became on one target, and the command that shows it again.</summary>
/// <param name="Entry">The entry: an ID of the list, or a file of the corpus.</param>
/// <param name="Command">The command that checks the entry on the target.</param>
/// <param name="Result">What the harness found.</param>
public sealed record CorpusOutcome(string Entry, string Command, KatTargetResult Result);

/// <summary>
/// Hands the runs of a corpus in as gate records (#4575): per target one record of the pair, with the
/// state each entry reached and the evidence for it - the frontend's log, the IR the backend took, the
/// manifest of the translation, and the same manifest with what the harness built, ran and compared. An
/// entry that was refused is named with its reason. The verdicts are the harness's; nothing is checked
/// again, and a state is only ever what <see cref="GateStates.Reached"/> makes of the evidence.
/// </summary>
/// <param name="recorder">Writes the records.</param>
/// <param name="language">The source language.</param>
/// <param name="profile">The source profile, as <c>spec/languages</c> names it.</param>
/// <param name="oracle">What the results were compared with.</param>
/// <param name="producer">Who made the expected values; never polypiler.</param>
public sealed partial class CorpusEvidence(GateRecorder recorder, string language, string profile, string oracle, string producer) {

  /// <summary>The option that names the gate directory.</summary>
  public const string Gates = "--gates";

  /// <summary>The option that names the commit the run is of.</summary>
  public const string Commit = "--commit";

  private static readonly UTF8Encoding _utf8 = new(false);

  /// <summary>
  /// The recorder a command line asks for. A record has to name its commit, since one of another commit
  /// does not count, so a run that does not know it records nothing and says so.
  /// </summary>
  /// <param name="options">The options, by name.</param>
  /// <param name="environmentCommit">The commit the environment names, which <see cref="Commit"/> overrides.</param>
  /// <param name="problem">Why the command line is refused, or <see langword="null"/>.</param>
  /// <returns>The recorder; <see langword="null"/> without <see cref="Gates"/>, and for a refused command line.</returns>
  public static GateRecorder? Recorder(IReadOnlyDictionary<string, string> options, string? environmentCommit, out string? problem) {
    ArgumentNullException.ThrowIfNull(options);
    problem = null;
    if (options.GetValueOrDefault(Gates) is not { } directory) {
      if (options.ContainsKey(Commit))
        problem = $"'{Commit}' names the commit of the records of '{Gates}', which is not given";
      return null;
    }

    var commit = options.GetValueOrDefault(Commit) ?? environmentCommit ?? "";
    if (directory.Length > 0 && Commit40().IsMatch(commit))
      return new(directory, commit);

    problem = directory.Length == 0 ? $"'{Gates}' needs a directory"
      : $"'{Gates}' needs the commit the run is of, 40 lower-case hexadecimal digits: '{Commit} <sha>' or {GateRecorder.CommitVariable}";
    return null;
  }

  /// <summary>Records the run of the entries on one target.</summary>
  /// <param name="target">The target.</param>
  /// <param name="outcomes">The entries, at least one.</param>
  /// <returns>The pair the record is of.</returns>
  /// <exception cref="CorpusException">A translation left no manifest or no IR, or the pair's file is no gate record.</exception>
  public PairKey Record(KatTarget target, IReadOnlyList<CorpusOutcome> outcomes) {
    ArgumentNullException.ThrowIfNull(target);
    ArgumentNullException.ThrowIfNull(outcomes);
    var translated = outcomes.Where(outcome => outcome.Result.Stage != KatStage.Refused).Select(outcome => (Outcome: outcome, Manifest: Manifest(outcome))).ToList();
    // A run in which everything was refused has no manifest that names the profile.
    var targetProfile = translated.Select(entry => entry.Manifest.Target.Profile).FirstOrDefault() ?? target.Profile ?? "default";
    var pair = new PairKey(language, target.Language, profile, Separators().Replace(targetProfile.ToLowerInvariant(), "-").Trim('-'));
    var entries = translated.Select(entry => new FixtureGate(entry.Outcome.Entry, this.Evidence(pair, entry.Outcome, entry.Manifest))).ToList();
    var refused = outcomes.Where(outcome => outcome.Result.Stage == KatStage.Refused)
      .Select(outcome => new RefusedEntry(outcome.Entry, outcome.Result.Reason is { Length: > 0 } reason ? reason : "no reason given")).ToList();
    try {
      recorder.RecordRun(pair, entries, refused);
    } catch (InvalidDataException exception) {
      throw CSharpCorpusList.Problem(exception.Message);
    }

    return pair;
  }

  private List<GateEvidence> Evidence(PairKey pair, CorpusOutcome outcome, Manifest generated) {
    var folder = Path.Combine(recorder.Root, "evidence", Path.GetFileNameWithoutExtension(pair.FileName), Unsafe().Replace(outcome.Entry, "_"));
    if (Directory.Exists(folder))
      Directory.Delete(folder, true);

    string Write(string name, byte[] bytes) {
      var path = Path.Combine(folder, name);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllBytes(path, bytes);
      return path;
    }

    var translation = outcome.Result.Translation!;
    var ir = Directory.EnumerateFiles(translation.Sources, "*" + IrSuffix).Order(StringComparer.Ordinal).FirstOrDefault()
      ?? throw CSharpCorpusList.Problem($"entry '{outcome.Entry}': the translation to {pair.To} left no IR");
    var log = Write("frontend.log", _utf8.GetBytes(translation.Log));
    var module = Write("module.ir.txt", File.ReadAllBytes(ir));
    var emitted = Write(Path.Combine("emitted", Core.Verification.Manifests.Manifest.FileName), _utf8.GetBytes(ManifestWriter.Serialize(generated)));
    var evidence = new List<GateEvidence> {
      recorder.Evidence(GateState.Parsed, log),
      recorder.Evidence(GateState.Lifted, module), // the pipeline verifies the module before the backend gets it,
      recorder.Evidence(GateState.Legalized, module), // and the backend refuses what is not legal for the target
      recorder.Evidence(GateState.Emitted, emitted)
    };
    if (outcome.Result.Stage != KatStage.Ran)
      return evidence;

    var (passed, failed) = (outcome.Result.Passed, outcome.Result.Failures.Count);
    var executed = passed > 0 || outcome.Result.Failures.Any(failure => !failure.EndsWith(": did not run", StringComparison.Ordinal));
    var ran = generated with {
      Build = new(outcome.Result.Target, outcome.Command, 0),
      Execution = executed ? new(outcome.Command, 0) : null,
      Verification = executed ? new(oracle, producer, new(generated.FloatingPoint?.Mode ?? "accurate", "exact", "signed-zero", [], [], new(passed, 0, 0, null)), passed + failed, passed, failed) : null
    };
    var run = Write(Path.Combine("run", Core.Verification.Manifests.Manifest.FileName), _utf8.GetBytes(ManifestWriter.Serialize(ran)));
    evidence.AddRange(new[] { GateState.Compiled, GateState.Executed, GateState.Verified }.Where(state => ran.State >= GateStates.ManifestStateOf(state)).Select(state => recorder.Evidence(state, run)));
    return evidence;
  }

  /// <summary>How the file of <c>translate --dump-ir</c> ends.</summary>
  private const string IrSuffix = ".ir.txt";

  private static Manifest Manifest(CorpusOutcome outcome) {
    var path = outcome.Result.Translation is { } translation ? Path.Combine(translation.Sources, Core.Verification.Manifests.Manifest.FileName) : "";
    var problems = new DiagnosticBag();
    return File.Exists(path) && ManifestReader.Read(path, problems) is { } manifest ? manifest
      : throw CSharpCorpusList.Problem($"entry '{outcome.Entry}': the translation to {outcome.Result.Target} left no valid manifest{string.Concat(problems.Items.Take(1).Select(problem => $": {problem.Message}"))}");
  }

  /// <summary>What a manifest writes between the parts of a profile, <c>es2022, esm</c>, and a pair's name cannot hold.</summary>
  [GeneratedRegex("[^a-z0-9.+_]+")]
  private static partial Regex Separators();

  [GeneratedRegex("[^A-Za-z0-9._-]")]
  private static partial Regex Unsafe();

  [GeneratedRegex("^[0-9a-f]{40}\\z", RegexOptions.CultureInvariant)]
  private static partial Regex Commit40();

}
