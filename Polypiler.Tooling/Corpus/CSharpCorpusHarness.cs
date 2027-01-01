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
/// translated to each target, run on the same cases, and every result compared. Where the original may
/// reject an input, a translation has to reject the same ones; a decoder gets the streams the original's
/// own encoder makes (#2944), with the same listed values where both take some (#3858). Of a folder (#4572)
/// all files are translated as they are, with the adapter that calls them beside them.
/// </summary>
/// <param name="runner">Starts polypiler and the toolchains.</param>
/// <param name="polypiler">The command line that starts polypiler.</param>
/// <param name="manifest">The corpus manifest with the fixtures.</param>
/// <param name="root">The repository root, below which the corpus is imported.</param>
/// <param name="work">The folder the programs and translations go to.</param>
public sealed class CSharpCorpusHarness(IProcessRunner runner, IReadOnlyList<string> polypiler, CorpusManifest manifest, string root, string work) {

  /// <summary>Whether the translations keep their IR, which evidence of them needs (#4575).</summary>
  public bool KeepIr { get; init; }

  /// <summary>Checks one entry on every target.</summary>
  /// <param name="entry">The entry.</param>
  /// <param name="targets">The targets.</param>
  /// <exception cref="CorpusException">The entry does not fit its file, or the original does not run or misses a published value (<c>PLY0026</c>).</exception>
  public CSharpCorpusRow Check(CSharpCorpusEntry entry, IReadOnlyList<KatTarget> targets) {
    ArgumentNullException.ThrowIfNull(entry);
    ArgumentNullException.ThrowIfNull(targets);
    var fixture = manifest.Fixture(entry.Fixture) ?? throw CSharpCorpusList.Problem($"entry '{entry.Id}' names the unknown fixture '{entry.Fixture}'");
    var pin = fixture.PinOf(manifest.Repository(fixture.Repository)!);
    var names = (entry.IsFolder ? this.Imported(fixture, pin) : fixture.Files.Where(file => !CorpusFixtureEntry.IsPattern(file))).Where(file => file.EndsWith(".cs", StringComparison.Ordinal)).ToList();
    var files = names.Select(file => CorpusImporter.FilePath(root, pin.Name, pin.Commit, file)).ToList();
    if (files.FirstOrDefault(file => !File.Exists(file)) is { } missing)
      throw CSharpCorpusList.Problem($"entry '{entry.Id}': '{missing}' is not imported; run '{Program.Name} corpus import --fixture {fixture.Id}'");

    var texts = files.Select(File.ReadAllText).ToList();
    var adapter = entry.Adapter is { } members ? CSharpCorpusSource.Adapter(entry, members, texts) : null;
    if (adapter is not null)
      texts.Insert(0, adapter);
    var source = CSharpCorpusSource.Cut(entry, texts[0], fixture.Licence, [.. texts.Skip(1)]);
    var folder = Path.Combine(work, entry.Id);
    if (Directory.Exists(folder))
      Directory.Delete(folder, true);
    var whole = Path.Combine(folder, Whole);
    if (entry.IsFolder)
      foreach (var (name, file) in names.Zip(files)) {
        var copy = Path.Combine(whole, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllBytes(copy, File.ReadAllBytes(file)); // not a copy, which would be read-only as the import is
      }

    if (adapter is not null) {
      // The translated module is named after the first public static class, by the paths of the files.
      files.Insert(0, entry.IsFolder ? Path.Combine(whole, "Adapter", entry.Type + ".cs") : Path.Combine(folder, "adapter", entry.Type + ".cs"));
      Directory.CreateDirectory(Path.GetDirectoryName(files[0])!);
      File.WriteAllText(files[0], adapter);
    }

    var streams = new Dictionary<string, IReadOnlyList<CSharpCorpusStream>>(StringComparer.Ordinal);
    foreach (var (method, signature) in entry.Methods.Zip(source.Methods))
      if (method.Decodes is { } encoder)
        streams[method.Name] = this.Streams(entry, method, signature, encoder, files, folder);

    var cases = CSharpCorpusCases.Of(entry, source.Methods, streams);

    var expected = this.Original(entry, source, cases, files, Path.Combine(folder, "original"));
    var input = entry.IsFolder ? whole : Path.Combine(folder, source.Type + ".cs");
    if (!entry.IsFolder)
      File.WriteAllText(input, source.Text);
    return new(entry, cases.Count(checking => checking.Vector is not null), cases.Count, [.. targets.Select(target => this.Translated(target, entry, source, cases, expected, input, Path.Combine(folder, target.Name)))]);
  }

  /// <summary>The folder below that of a folder entry that is given to <c>translate</c>.</summary>
  private const string Whole = "input";

  /// <summary>The imported files of a fixture, a pattern as every file it matches (#4572).</summary>
  private List<string> Imported(CorpusFixtureEntry fixture, CorpusRepository pin) {
    var imported = CorpusImporter.FilePath(root, pin.Name, pin.Commit, "");
    var all = Directory.Exists(imported) ? Directory.EnumerateFiles(imported, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(imported, file).Replace(Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal).ToList() : [];
    return [.. fixture.Files.SelectMany(file => {
      if (!CorpusFixtureEntry.IsPattern(file))
        return [file];

      var pattern = GlobPattern.Parse(file);
      return all.Where(pattern.IsMatch);
    }).Distinct(StringComparer.Ordinal)];
  }

  /// <summary>What an encoder of the original makes of every generated span, with every listed value of a parameter it shares with the decoder.</summary>
  private List<CSharpCorpusStream> Streams(CSharpCorpusEntry entry, CSharpCorpusMethod method, CSharpCorpusSignature decoder, string encoder, IReadOnlyList<string> files, string folder) {
    if (decoder.Parameters.Where((_, index) => !CSharpCorpusCases.IsListed(method, decoder, index)).ToList() is not ([CSharpCorpusSource.Span] or [CSharpCorpusSource.Span, "int"]))
      throw CSharpCorpusList.Problem($"entry '{entry.Id}': {entry.Type}.{decoder.Name} takes no stream: a decoder has the parameters {CSharpCorpusSource.Span} and, where it takes the decoded length, int, besides those with listed values");

    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': {decoder.Name} names the encoder '{encoder}', {reason}");

    if (encoder.Split('.') is not [{ Length: > 0 } type, { Length: > 0 } name])
      throw Problem("which is not <Type>.<Method>");

    var text = files.Select(File.ReadAllText).FirstOrDefault(file => CSharpCorpusSource.Declares(file, type)) ?? throw Problem($"whose class no file of '{entry.Fixture}' declares");
    var encoding = entry with { Type = type, Methods = [new(name, [])], Uses = null }; // the original is compiled whole
    var source = CSharpCorpusSource.Cut(encoding, text, "");
    var made = source.Methods[0];
    if (made is not { Parameters: [CSharpCorpusSource.Span, ..], Returns: CSharpCorpusSource.Bytes } || made.Names.Skip(1).Any(parameter => method.Values?.ContainsKey(parameter) != true))
      throw Problem($"which does not make {CSharpCorpusSource.Bytes} of {CSharpCorpusSource.Span} and parameters whose values {decoder.Name} lists");

    var shared = new CSharpCorpusMethod(name, [], Values: made.Names.Skip(1).ToDictionary(parameter => parameter, parameter => method.Values![parameter]));
    var calls = CSharpCorpusCases.Listed(encoding, shared, made).SelectMany(_ => CSharpCorpusCases.Spans(entry.IsFolder), (values, span) => (Values: values, Span: span)).ToList();
    var cases = calls.Select(call => new CSharpCorpusCase(name, [call.Span, .. made.Names.Skip(1).Select(parameter => call.Values[parameter])], null)).ToList();
    return [.. calls.Zip(this.Original(encoding, source, cases, files, Path.Combine(folder, encoder)), (call, stream) => new CSharpCorpusStream(stream, call.Span == "-" ? 0 : call.Span.Length / 2) { Values = call.Values })];
  }

  /// <summary>The results of the original, the published ones as published; one that throws is a result only where its method may.</summary>
  private string[] Original(CSharpCorpusEntry entry, CSharpCorpusSource source, IReadOnlyList<CSharpCorpusCase> cases, IReadOnlyList<string> files, string folder) {
    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': {reason}");

    var (results, run) = this.Run("csharp", CSharpCorpusDriver.WriteCSharp(folder, source, files), cases, folder);
    if (results.Length != cases.Count)
      throw Problem($"the original gives {results.Length} of {cases.Count} results: {Reason("csharp", run)}");

    foreach (var (checking, result) in cases.Zip(results)) {
      if (Threw(result) && !entry.Methods.First(method => method.Name == checking.Method).Throws)
        throw Problem($"the original fails on {checking.Shown}: {result[2..]}");
      if (checking.Published is { } published && !Agree(published, result))
        throw Problem($"the original gives {CSharpCorpusCase.Short(result)} for {checking.Shown}, the vector expects {CSharpCorpusCase.Short(checking.Vector!.Expected)}");
    }

    // Two programs that reject everything agree on nothing.
    if (cases.Zip(results).GroupBy(outcome => outcome.First.Method).FirstOrDefault(outcomes => outcomes.All(outcome => Threw(outcome.Second))) is { } always)
      throw Problem($"the original returns for no input of {always.Key}");

    return results;
  }

  private KatTargetResult Translated(KatTarget target, CSharpCorpusEntry entry, CSharpCorpusSource source, IReadOnlyList<CSharpCorpusCase> cases, string[] expected, string input, string folder) {
    var sources = Path.Combine(folder, CSharpCorpusDriver.Sources);
    var argv = new List<string>(polypiler) { "translate", input, "--from", "csharp", "--to", target.Language, "--output", sources };
    if (target.Profile is { } profile)
      argv.AddRange(["--profile", profile]);
    if (target.Language == "csharp" && source.Namespace.Length > 0)
      argv.AddRange(["--namespace", source.Namespace]);
    if (entry.IsFolder)
      argv.Add("--implicit-usings");
    if (this.KeepIr)
      argv.Add(KatTranslation.KeepIr);
    var translation = runner.Run(argv, KatHarness.TranslateTimeout);
    if (translation.ExitCode != 0)
      return new(target.Name, KatStage.Refused, KatHarness.FirstProblem(translation.TimedOut ? "the translation timed out" : translation.StandardError + "\n" + translation.StandardOutput, ": error "), 0, []);

    var left = new KatTranslation(sources, translation.StandardOutput + translation.StandardError);
    var (results, run) = this.Run(target.Language, CSharpCorpusDriver.Write(folder, target.Language, source), cases, folder);
    if (results.Length == 0)
      return new(target.Name, KatStage.BuildFailed, Reason(target.Language, run), 0, []) { Translation = left };

    var failures = cases.Select((checking, index) => (checking.Shown, Expected: expected[index], Given: index < results.Length ? results[index] : null))
      .Where(outcome => outcome.Given is null || !Agree(outcome.Expected, outcome.Given))
      .Select(outcome => $"{outcome.Shown}: {(outcome.Given is null ? "did not run" : Difference(outcome.Expected, outcome.Given))}")
      .ToList();
    return new(target.Name, KatStage.Ran, null, cases.Count - failures.Count, failures) { Translation = left };
  }

  private static bool Threw(string result) => result.StartsWith(CSharpCorpusDriver.Thrown, StringComparison.Ordinal);

  /// <summary>Whether two results are the same, or both programs rejected the input: each language has exceptions of its own.</summary>
  private static bool Agree(string expected, string given) => Threw(expected) ? Threw(given) : expected == given;

  /// <summary>How two results differ: both of them, or of a long sequence of bytes the first byte that differs.</summary>
  private static string Difference(string expected, string given) {
    if (Threw(expected))
      return $"expected {expected}, got {CSharpCorpusCase.Short(given)}";
    if (!given.All(char.IsAsciiHexDigit) || Math.Max(expected.Length, given.Length) <= 40)
      return $"expected {CSharpCorpusCase.Short(expected)}, got {given}";

    var at = expected.Zip(given).TakeWhile(pair => pair.First == pair.Second).Count() / 2;
    return 2 * at >= expected.Length
      ? $"expected the end after byte {at}, got {given[(2 * at)..][..2]}"
      : $"expected byte {at + 1} of {expected.Length / 2} to be {expected[(2 * at)..][..2]}, got {(2 * at < given.Length ? given[(2 * at)..][..2] : "the end")}";
  }

  /// <summary>
  /// Whether the program computes in the process that is started: its processor time limits it then, so that a loaded machine
  /// does not (#3786). A build has children, whose processor time the runner does not see.
  /// </summary>
  private static bool RunsInOneProcess(string language) => language is "python" or "perl";

  /// <summary>Runs a program on the cases; one that does not build writes no results.</summary>
  private (string[] Results, ProcessResult Run) Run(string language, IReadOnlyList<string> argv, IReadOnlyList<CSharpCorpusCase> cases, string folder) {
    File.WriteAllText(Path.Combine(folder, CSharpCorpusDriver.Cases), string.Concat(cases.Select(checking => checking.Line + "\n")));
    var run = RunsInOneProcess(language) ? runner.Run(argv, KatHarness.TestTimeout, KatHarness.TestWallCeiling) : runner.Run(argv, KatHarness.TestTimeout);
    var results = Path.Combine(folder, CSharpCorpusDriver.Results);
    return (File.Exists(results) ? File.ReadAllLines(results) : [], run);
  }

  private const string _program = "the build and the run";

  private static string Reason(string language, ProcessResult run)
    => run.TimedOut ? RunsInOneProcess(language) ? KatHarness.TimedOut(run, _program) : $"{_program} timed out" : CSharpCorpusDriver.FirstError(language, run.StandardError + "\n" + run.StandardOutput);

}
