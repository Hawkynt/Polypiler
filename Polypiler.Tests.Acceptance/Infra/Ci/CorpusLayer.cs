using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Gates;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Support;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Corpus;

namespace Polypiler.Tests.Acceptance.Infra.Ci;

/// <summary>
/// What the full cross-corpus layer (#30) runs for an entry of <c>tooling/corpus/matrix.yaml</c>: the fixture's
/// own vectors through its source harness in the sandbox, then each pair translated twice, its manifest
/// held to <c>verified</c>, the two outputs compared as a rebuild, the output scanned as a distribution,
/// and only then the gate evidence recorded. The upstream files run as the corpus pins them: copied, with
/// the harness, into the run's own directory, never into the repository.
/// </summary>
internal static class CorpusLayer {

  /// <summary>The target of the fake pair, whose translation is <c>tests/fixtures/infra/ci/corpus/fake-pair/translate.mjs</c>, the case its target profile.</summary>
  public const string FakePair = "fake-pair";

  /// <summary>The limits a source harness runs under unless a test gives others.</summary>
  public static RunLimits SourceLimits { get; } = RunnerTesting.Limits(wallTime: TimeSpan.FromMinutes(2));

  private static string Root => PrototypeFixture.RepositoryRoot;

  /// <summary>The files a fixture needs, as the corpus pins them, by their path in the repository.</summary>
  /// <exception cref="AssertionException">A file is missing or differs from the lock (<see cref="CorpusFixture.Open(string)"/>).</exception>
  public static (CorpusFixtureEntry Fixture, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Files) Fixture(string id) {
    var file = CorpusFixture.Open(id);
    var fixture = CorpusManifest.Load(Path.Combine(Root, CorpusManifest.RepositoryPath)).Fixture(id)!;
    var checkout = file[..^fixture.Path.Length];
    return (fixture, fixture.Files.ToDictionary(path => path, path => (ReadOnlyMemory<byte>)File.ReadAllBytes(Path.Combine(checkout, path)), StringComparer.Ordinal));
  }

  /// <summary>Runs an entry's source harness on its fixture in the sandbox: <c>&lt;toolchain&gt; harness.mjs &lt;fixture path&gt;</c>.</summary>
  public static RunResult RunSource(CorpusMatrixEntry entry, RunLimits? limits = null) {
    var (fixture, files) = Fixture(entry.Fixture);
    var harness = Path.GetFileName(entry.Source.Harness);
    var plan = new RunPlan(
      new Dictionary<string, ReadOnlyMemory<byte>>(files, StringComparer.Ordinal) { [harness] = File.ReadAllBytes(Path.Combine(Root, entry.Source.Harness)) },
      [], new ProcessSpec(entry.Source.Toolchain, [harness, fixture.Path]), limits ?? SourceLimits, TrustLevel.Trusted);
    return new CrossLanguageRunner(RunnerTesting.Host, RunnerTesting.Toolchains).RunAsync(plan).GetAwaiter().GetResult();
  }

  /// <summary>Why a source run fails the entry, or <see langword="null"/> when its vectors passed.</summary>
  public static string? SourceFailure(RunResult result) => result.Outcome switch {
    RunOutcome.Completed => CorpusMatrix.SourceFailure(Encoding.UTF8.GetString(result.Stdout.Span), result.ExitCode),
    _ => $"source harness {result.Outcome}: {string.Join("; ", result.Diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"))}"
  };

  /// <summary>A pair's translation into a directory: the fake pair's script, or the real <c>polypiler translate</c>.</summary>
  public static CommandResult Translate(CorpusMatrixEntry entry, CorpusMatrixPair pair, string fixtureFile, string output) {
    if (pair.To == FakePair)
      return Node(Path.Combine(Root, "tests", "fixtures", "infra", "ci", "corpus", "fake-pair", "translate.mjs"), pair.TargetProfile, output, Root);

    string[] exports = [.. pair.Exports.SelectMany(name => new[] { "--export", name })];
    return Toolchain.Executable(Path.GetDirectoryName(output)!, ["translate", fixtureFile, "--from", entry.Source.Language, "--to", pair.To, "--profile", pair.TargetProfile, .. exports, "--output", output]);
  }

  /// <summary>
  /// Checks a pair in a scratch directory and records its gate evidence there when it passes: translated
  /// twice with exit code 0, a manifest that is valid and <c>verified</c>, two outputs that are the same
  /// tree, and an output that passes the distribution scan.
  /// </summary>
  /// <param name="entry">The entry.</param>
  /// <param name="pair">The pair.</param>
  /// <param name="scratch">A directory of the test's own; its <c>gates</c> folder receives the record unless <paramref name="gates"/> names another.</param>
  /// <param name="translate">The translation, by output directory.</param>
  /// <param name="gates">The gate directory that receives the record, or <see langword="null"/> for the scratch directory's <c>gates</c> folder.</param>
  /// <returns>Why the pair fails, or <see langword="null"/>.</returns>
  public static string? CheckPair(CorpusMatrixEntry entry, CorpusMatrixPair pair, string scratch, Func<string, CommandResult> translate, string? gates = null) {
    var name = $"pair {entry.Source.Language} -> {pair.To}";
    var first = Path.Combine(scratch, "first");
    var translated = translate(first);
    if (translated.ExitCode != 0)
      return $"{name} ended with exit code {translated.ExitCode}";

    var manifestFile = Path.Combine(first, Manifest.FileName);
    if (!File.Exists(manifestFile))
      return $"{name} wrote no manifest";

    var bag = new DiagnosticBag();
    if (!ManifestValidator.Validate(manifestFile, bag) || ManifestReader.Read(manifestFile, new DiagnosticBag()) is not { } manifest)
      return $"{name}: {bag.Items[0].Code}: {bag.Items[0].Message}";
    if (manifest.State != ManifestState.Verified)
      return $"{name}: manifest state {manifest.State.ToString().ToLowerInvariant()}";

    var second = Path.Combine(scratch, "second");
    if (translate(second).ExitCode != 0)
      return $"{name} ended with another exit code the second time";

    var rebuilt = Toolchain.Tooling(scratch, "rebuild", "compare", first, second);
    if (rebuilt.ExitCode != 0)
      return $"{name} does not rebuild: {rebuilt.Stderr.Trim()}";

    var licensed = Toolchain.Tooling(Root, "licenses", "scan", "--mode", "distribution", "--root", first, "--report", Path.Combine(scratch, "licenses", "report.json"));
    if (licensed.ExitCode != 0)
      return $"{name} fails the distribution scan: {licensed.Stderr.Trim()}";

    var recorder = new GateRecorder(gates ?? Path.Combine(scratch, "gates"));
    var key = new PairKey(entry.Source.Language, pair.To, entry.Source.Profile, pair.TargetProfile);
    var evidence = Path.Combine(recorder.Root, "evidence", Path.GetFileNameWithoutExtension(key.FileName), entry.Fixture, Manifest.FileName);
    Directory.CreateDirectory(Path.GetDirectoryName(evidence)!);
    File.Copy(manifestFile, evidence, true);
    foreach (var state in new[] { GateState.Emitted, GateState.Compiled, GateState.Executed, GateState.Verified })
      recorder.Record(key, entry.Fixture, recorder.Evidence(state, evidence));
    return null;
  }

  /// <summary>Runs <c>node</c> on a script outside the sandbox: the fake translation writes where it is told.</summary>
  private static CommandResult Node(string script, params string[] arguments) {
    var start = new System.Diagnostics.ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add(script);
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return new(process.ExitCode, output, error.Result);
  }

}
