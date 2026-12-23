using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;
using Polypiler.Core;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tooling.Corpus;

/// <summary>How a fixture's own vectors run in its source language.</summary>
/// <param name="Language">The language as <c>polypiler --from</c> names it.</param>
/// <param name="Profile">The source profile.</param>
/// <param name="Toolchain">The key of <c>tooling/toolchains.lock</c> the harness runs on.</param>
/// <param name="Harness">The harness, a path in the repository.</param>
public sealed record CorpusMatrixSource(string Language, string Profile, string Toolchain, string Harness);

/// <summary>A translation pair registered for a fixture.</summary>
/// <param name="To">The target language as <c>polypiler --to</c> names it.</param>
/// <param name="TargetProfile">The target profile.</param>
/// <param name="Exports">The symbols the pair exports and verifies.</param>
/// <param name="Issue">The backlog ID of the issue that registered the pair.</param>
public sealed record CorpusMatrixPair(string To, string TargetProfile, IReadOnlyList<string> Exports, string Issue);

/// <summary>What the corpus layer runs for one pinned fixture.</summary>
/// <param name="Fixture">The fixture ID of <c>tooling/corpus/corpus.yaml</c>.</param>
/// <param name="Source">How its own vectors run.</param>
/// <param name="Pairs">Its translation pairs.</param>
public sealed record CorpusMatrixEntry(string Fixture, CorpusMatrixSource Source, IReadOnlyList<CorpusMatrixPair> Pairs);

/// <summary>
/// <c>tooling/corpus/matrix.yaml</c> (#30): what the full cross-corpus layer runs - for each pinned fixture
/// its vectors in its source language through a harness, then every registered translation pair. Its
/// format is <c>spec/schemas/corpus-matrix.schema.json</c>; on top of the schema every fixture is one of
/// <c>tooling/corpus/corpus.yaml</c>, every toolchain a key of the toolchain lock, the matrix is not
/// empty, the entries are sorted by fixture and the pairs by <c>to</c> then <c>targetProfile</c>; each
/// violation is <c>PLY0026</c> with the matrix path.
/// </summary>
/// <param name="Entries">The entries, sorted by fixture.</param>
public sealed partial record CorpusMatrix(IReadOnlyList<CorpusMatrixEntry> Entries) {

  /// <summary>Where the matrix is, relative to the repository root.</summary>
  public const string RepositoryPath = "tooling/corpus/matrix.yaml";

  /// <summary>The name of the embedded schema.</summary>
  public const string SchemaResource = "corpus-matrix.schema.json";

  private static readonly Lazy<JsonSchema> _schema = new(() => {
    using var stream = typeof(CorpusMatrix).Assembly.GetManifestResourceStream(SchemaResource)!;
    using var reader = new StreamReader(stream);
    return JsonSchema.FromText(reader.ReadToEnd(), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
  });

  private static readonly EvaluationOptions _evaluation = new() { OutputFormat = OutputFormat.List };

  /// <summary>Whether any entry has a pair: from then on an entry that runs in one language only is an error, not a notice.</summary>
  public bool HasPairs => this.Entries.Any(entry => entry.Pairs.Count > 0);

  /// <summary>Reads and checks the matrix of a repository.</summary>
  /// <param name="root">The repository root.</param>
  /// <param name="corpus">The corpus manifest whose fixtures the matrix may name.</param>
  /// <param name="toolchains">The keys of the toolchain lock.</param>
  /// <param name="matrix">The matrix when it is valid.</param>
  /// <returns>The problems; empty for a valid matrix.</returns>
  public static IReadOnlyList<Diagnostic> Load(string root, CorpusManifest corpus, IReadOnlySet<string> toolchains, out CorpusMatrix? matrix) {
    ArgumentNullException.ThrowIfNull(root);
    matrix = null;
    var path = Path.Combine(root, RepositoryPath.Replace('/', Path.DirectorySeparatorChar));
    string text;
    try {
      text = File.ReadAllText(path);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return [CorpusDiagnostics.Manifest($"{RepositoryPath}: cannot be read: {exception.Message}")];
    }

    return Parse(text, RepositoryPath, corpus, toolchains, out matrix);
  }

  /// <summary>Reads and checks the text of a matrix.</summary>
  /// <param name="text">The YAML.</param>
  /// <param name="file">The name the diagnostics give the file.</param>
  /// <param name="corpus">The corpus manifest whose fixtures the matrix may name.</param>
  /// <param name="toolchains">The keys of the toolchain lock.</param>
  /// <param name="matrix">The matrix when it is valid.</param>
  /// <returns>The problems, each a <c>PLY0026</c> naming the file; empty for a valid matrix.</returns>
  public static IReadOnlyList<Diagnostic> Parse(string text, string file, CorpusManifest corpus, IReadOnlySet<string> toolchains, out CorpusMatrix? matrix) {
    ArgumentNullException.ThrowIfNull(text);
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(corpus);
    ArgumentNullException.ThrowIfNull(toolchains);
    matrix = null;
    Diagnostic Problem(string reason) => CorpusDiagnostics.Manifest($"{file}: {reason}");

    JsonNode? document;
    try {
      document = YamlToJson.Read(text, out _);
    } catch (YamlToJsonException exception) {
      return [Problem(exception.Message)];
    }

    var results = _schema.Value.Evaluate(JsonSerializer.SerializeToElement(document), _evaluation);
    if (!results.IsValid)
      return [.. Ci.CiLayer.SchemaErrors(results).Distinct().Select(Problem)];

    var entries = document!["entries"]!.AsArray().Select(node => Entry(node!.AsObject())).ToList();
    var problems = new List<Diagnostic>();
    if (entries.Count == 0)
      problems.Add(Problem("matrix is empty"));

    foreach (var entry in entries) {
      if (corpus.Fixture(entry.Fixture) is null)
        problems.Add(Problem($"unknown fixture '{entry.Fixture}'"));
      if (!toolchains.Contains(entry.Source.Toolchain))
        problems.Add(Problem($"fixture '{entry.Fixture}': unknown toolchain '{entry.Source.Toolchain}'"));
      foreach (var (first, second) in entry.Pairs.Zip(entry.Pairs.Skip(1)))
        if (string.CompareOrdinal(first.To, second.To) > 0 || (first.To == second.To && string.CompareOrdinal(first.TargetProfile, second.TargetProfile) >= 0))
          problems.Add(Problem($"fixture '{entry.Fixture}': the pairs are not sorted by to and targetProfile: '{first.To} {first.TargetProfile}' before '{second.To} {second.TargetProfile}'"));
    }

    foreach (var (first, second) in entries.Zip(entries.Skip(1)))
      if (string.CompareOrdinal(first.Fixture, second.Fixture) >= 0)
        problems.Add(Problem($"the entries are not sorted by fixture: '{first.Fixture}' before '{second.Fixture}'"));

    if (problems.Count == 0)
      matrix = new(entries);
    return problems;
  }

  /// <summary>
  /// The minimum-pairs rule of PRD §7.1 item 7: every fixture runs in at least two languages, its source and
  /// a pair. Until any pair is registered an entry with none is a notice; from then on it is <c>PLY0076</c>.
  /// </summary>
  /// <returns>The notices, and the errors.</returns>
  public (IReadOnlyList<string> Notices, IReadOnlyList<Diagnostic> Errors) MinimumPairs() {
    var single = this.Entries.Where(entry => entry.Pairs.Count == 0)
      .Select(entry => $"corpus fixture '{entry.Fixture}' runs in one language only ({entry.Source.Language}); PRD §7.1 item 7 asks for at least two")
      .ToList();
    return this.HasPairs ? ([], [.. single.Select(Ci.CiDiagnostics.UnrunWith)]) : (single, []);
  }

  /// <summary>
  /// What a source harness's run says: <see langword="null"/> when it ran at least one vector and none failed,
  /// otherwise why the entry fails - no vectors, failed vectors, output that does not end in the summary
  /// line, or an exit code that disagrees with the summary.
  /// </summary>
  /// <param name="output">The harness's standard output.</param>
  /// <param name="exitCode">Its exit code.</param>
  /// <returns>The failure, or <see langword="null"/>.</returns>
  public static string? SourceFailure(string output, int exitCode) {
    ArgumentNullException.ThrowIfNull(output);
    var last = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')[^1];
    var summary = Summary().Match(last);
    if (!summary.Success)
      return exitCode == 0 ? "source harness output not understood" : $"source harness exited with {exitCode.ToString(CultureInfo.InvariantCulture)} without a summary";

    var count = long.Parse(summary.Groups["count"].Value, CultureInfo.InvariantCulture);
    var failed = long.Parse(summary.Groups["failed"].Value, CultureInfo.InvariantCulture);
    if (failed > 0)
      return $"source vectors failed: {failed.ToString(CultureInfo.InvariantCulture)} of {count.ToString(CultureInfo.InvariantCulture)}";
    if (count == 0)
      return "source harness ran no vectors";

    return exitCode == 0 ? null : $"source harness exited with {exitCode.ToString(CultureInfo.InvariantCulture)} after '{last}'";
  }

  private static CorpusMatrixEntry Entry(JsonObject entry) {
    var source = entry["source"]!.AsObject();
    return new(
      Text(entry["fixture"]),
      new(Text(source["language"]), Text(source["profile"]), Text(source["toolchain"]), Text(source["harness"])),
      [.. entry["pairs"]!.AsArray().Select(pair => new CorpusMatrixPair(
        Text(pair!["to"]), Text(pair["targetProfile"]), [.. pair["exports"]!.AsArray().Select(Text)], Text(pair["issue"])))]);
  }

  private static string Text(JsonNode? node) => node!.GetValue<string>();

  [GeneratedRegex(@"^(?<count>\d+) vectors, (?<failed>\d+) failed$", RegexOptions.CultureInvariant)]
  private static partial Regex Summary();

}
