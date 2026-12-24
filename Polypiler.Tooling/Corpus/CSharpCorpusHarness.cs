using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Corpus;

/// <summary>What the targets made of one entry.</summary>
/// <param name="Entry">The entry.</param>
/// <param name="Vectors">How many of the cases are published values, each of which the original reproduced.</param>
/// <param name="Cases">All cases, generated ones included.</param>
/// <param name="Targets">The targets, in the order they were asked for.</param>
public sealed record CSharpCorpusRow(CSharpCorpusEntry Entry, int Vectors, int Cases, IReadOnlyList<KatTargetResult> Targets);

/// <summary>
/// Holds the translations of a class of a pinned C# file against the original (#2886): the unmodified
/// files of the fixture are compiled and run by <c>dotnet</c> on every case, then the class is
/// translated to each target, run on the same cases, and every result compared.
/// </summary>
/// <param name="runner">Starts polypiler and the toolchains.</param>
/// <param name="polypiler">The command line that starts polypiler.</param>
/// <param name="manifest">The corpus manifest with the fixtures.</param>
/// <param name="root">The repository root, below which the corpus is imported.</param>
/// <param name="work">The folder the programs and translations go to.</param>
public sealed class CSharpCorpusHarness(IProcessRunner runner, IReadOnlyList<string> polypiler, CorpusManifest manifest, string root, string work) {

  /// <summary>Checks one entry on every target.</summary>
  /// <param name="entry">The entry.</param>
  /// <param name="targets">The targets.</param>
  /// <exception cref="CorpusException">The entry does not fit its file, or the original does not run or misses a published value (<c>PLY0026</c>).</exception>
  public CSharpCorpusRow Check(CSharpCorpusEntry entry, IReadOnlyList<KatTarget> targets) {
    ArgumentNullException.ThrowIfNull(entry);
    ArgumentNullException.ThrowIfNull(targets);
    var fixture = manifest.Fixture(entry.Fixture) ?? throw CSharpCorpusList.Problem($"entry '{entry.Id}' names the unknown fixture '{entry.Fixture}'");
    var pin = fixture.PinOf(manifest.Repository(fixture.Repository)!);
    var files = fixture.Files.Where(file => file.EndsWith(".cs", StringComparison.Ordinal) && !CorpusFixtureEntry.IsPattern(file)).Select(file => CorpusImporter.FilePath(root, pin.Name, pin.Commit, file)).ToList();
    if (files.FirstOrDefault(file => !File.Exists(file)) is { } missing)
      throw CSharpCorpusList.Problem($"entry '{entry.Id}': '{missing}' is not imported; run '{Program.Name} corpus import --fixture {fixture.Id}'");

    var source = CSharpCorpusSource.Cut(entry, File.ReadAllText(files[0]), fixture.Licence);
    var cases = CSharpCorpusCases.Of(entry, source.Methods);
    var folder = Path.Combine(work, entry.Id);
    if (Directory.Exists(folder))
      Directory.Delete(folder, true);

    var expected = this.Original(entry, source, cases, files, Path.Combine(folder, "original"));
    var input = Path.Combine(folder, source.Type + ".cs");
    File.WriteAllText(input, source.Text);
    return new(entry, cases.Count(checking => checking.Vector is not null), cases.Count, [.. targets.Select(target => this.Translated(target, source, cases, expected, input, Path.Combine(folder, target.Name)))]);
  }

  /// <summary>The results of the original, each a number, the published ones as published.</summary>
  private string[] Original(CSharpCorpusEntry entry, CSharpCorpusSource source, IReadOnlyList<CSharpCorpusCase> cases, IReadOnlyList<string> files, string folder) {
    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': {reason}");

    var (results, run) = this.Run(CSharpCorpusDriver.WriteCSharp(folder, source, files), cases, folder);
    if (results.Length != cases.Count)
      throw Problem($"the original gives {results.Length} of {cases.Count} results: {Reason("csharp", run)}");

    foreach (var (checking, result) in cases.Zip(results)) {
      if (result.StartsWith('!'))
        throw Problem($"the original fails on {checking.Shown}: {result[2..]}");
      if (checking.Vector is { } vector && CSharpCorpusCases.Number(vector.Expected) != CSharpCorpusCases.Number(result))
        throw Problem($"the original gives {result} for {checking.Shown}, the vector expects {vector.Expected}");
    }

    return results;
  }

  private KatTargetResult Translated(KatTarget target, CSharpCorpusSource source, IReadOnlyList<CSharpCorpusCase> cases, string[] expected, string input, string folder) {
    var argv = new List<string>(polypiler) { "translate", input, "--from", "csharp", "--to", target.Language, "--output", Path.Combine(folder, CSharpCorpusDriver.Sources) };
    if (target.Profile is { } profile)
      argv.AddRange(["--profile", profile]);
    if (target.Language == "csharp" && source.Namespace.Length > 0)
      argv.AddRange(["--namespace", source.Namespace]);
    var translation = runner.Run(argv, KatHarness.TranslateTimeout);
    if (translation.ExitCode != 0)
      return new(target.Name, KatStage.Refused, KatHarness.FirstProblem(translation.TimedOut ? "the translation timed out" : translation.StandardError + "\n" + translation.StandardOutput, ": error "), 0, []);

    var (results, run) = this.Run(CSharpCorpusDriver.Write(folder, target.Language, source), cases, folder);
    if (results.Length == 0)
      return new(target.Name, KatStage.BuildFailed, Reason(target.Language, run), 0, []);

    var failures = cases.Select((checking, index) => (checking.Shown, Expected: expected[index], Given: index < results.Length ? results[index] : null))
      .Where(outcome => outcome.Given != outcome.Expected)
      .Select(outcome => $"{outcome.Shown}: {(outcome.Given is null ? "did not run" : $"expected {outcome.Expected}, got {outcome.Given}")}")
      .ToList();
    return new(target.Name, KatStage.Ran, null, cases.Count - failures.Count, failures);
  }

  /// <summary>Runs a program on the cases; one that does not build writes no results.</summary>
  private (string[] Results, ProcessResult Run) Run(IReadOnlyList<string> argv, IReadOnlyList<CSharpCorpusCase> cases, string folder) {
    File.WriteAllText(Path.Combine(folder, CSharpCorpusDriver.Cases), string.Concat(cases.Select(checking => checking.Line + "\n")));
    var run = runner.Run(argv, KatHarness.TestTimeout);
    var results = Path.Combine(folder, CSharpCorpusDriver.Results);
    return (File.Exists(results) ? File.ReadAllLines(results) : [], run);
  }

  private static string Reason(string language, ProcessResult run)
    => run.TimedOut ? "the build and the run timed out" : CSharpCorpusDriver.FirstError(language, run.StandardError + "\n" + run.StandardOutput);

}
