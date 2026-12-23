using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Polypiler.Catalog;
using Polypiler.Catalog.Naming;
using Polypiler.Core;
using Polypiler.Core.Verification.Gates;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tooling.Catalog.Store;

/// <summary>What <see cref="CatalogIndexBuilder.Build"/> made of a spec tree.</summary>
/// <param name="IndexJson">The canonical text of <c>index.json</c>; <see langword="null"/> when there is any problem.</param>
/// <param name="Problems">
/// The problems: those of rule <see cref="CatalogIndexBuilder.StoreRule"/> are reported as <c>PLY0902</c>, those of a
/// naming rule of <see cref="NamingRules"/> as <c>PLY0908</c>, every other one is a model rule of the built index,
/// reported as <c>PLY0900</c>.
/// </param>
public sealed record IndexBuildResult(string? IndexJson, ImmutableArray<CatalogProblem> Problems) {

  /// <summary>The entries of the index.</summary>
  public int Entries { get; init; }

  /// <summary>The deprecated documents left out.</summary>
  public int Deprecated { get; init; }

  /// <summary>What the spec validator found in the catalogue family when the tree is invalid; empty otherwise.</summary>
  public ImmutableArray<Diagnostic> SpecProblems { get; init; } = [];

}

/// <summary>
/// Builds <c>index.json</c> from the documents of <c>spec/catalog/</c> (#602): one entry per document whose
/// <c>status</c> is <c>draft</c> or <c>normative</c>, its <c>targets</c> the rows <c>catalog/targets.json</c> holds for
/// it. The tree must pass <c>spec validate --family catalog</c>; inline vectors are at most
/// <see cref="MaxInlineBytes"/> bytes; every file under <c>vectors/</c> belongs to an entry and every vector set file
/// exists. The result is loaded back through <see cref="CatalogLoader"/> and held to <see cref="NamingRules"/>, so an
/// index that breaks a model rule or a naming rule is never returned. The bytes depend only on the documents and the targets file.
/// </summary>
/// <param name="rules">The licence policy the built index is loaded back with.</param>
public sealed class CatalogIndexBuilder(ILicenceRules rules) {

  /// <summary>The rule of every problem that is a store rule of this builder, reported as <c>PLY0902</c>.</summary>
  public const string StoreRule = "store";

  /// <summary>The largest inline input or output; a longer one belongs in a vector set.</summary>
  public const int MaxInlineBytes = 1024;

  /// <summary>The folder of the vector set files, below the catalogue directory.</summary>
  public const string VectorsFolder = "vectors";

  /// <summary>The file of the target states, below the catalogue directory (#603).</summary>
  public const string TargetsFile = "targets.json";

  /// <summary>The spec family the documents belong to.</summary>
  public const string Family = "catalog";

  private readonly ILicenceRules _rules = rules ?? throw new ArgumentNullException(nameof(rules));

  /// <summary>Builds the index.</summary>
  /// <param name="specs">The spec tree whose <c>catalog</c> family holds the documents.</param>
  /// <param name="catalogDirectory">The catalogue directory: the vector files and <c>targets.json</c>.</param>
  /// <returns>The index text, or the problems.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public IndexBuildResult Build(SpecTree specs, string catalogDirectory) {
    ArgumentNullException.ThrowIfNull(specs);
    ArgumentNullException.ThrowIfNull(catalogDirectory);
    var invalid = new SpecValidator(SpecFamilies.All).Run(specs, Family).Diagnostics.Where(problem => problem.Severity == DiagnosticSeverity.Error).ToImmutableArray();
    if (invalid.Length > 0)
      return new(null, [Store("spec tree is invalid")]) { SpecProblems = invalid };

    var problems = new List<CatalogProblem>();
    var (targets, targetsProblem) = Targets(catalogDirectory);
    if (targetsProblem is not null)
      problems.Add(Store(targetsProblem));

    var entries = new JsonArray();
    var deprecated = 0;
    var referenced = new SortedSet<string>(StringComparer.Ordinal);
    foreach (var document in specs.Documents.Where(document => document.Family == Family)) {
      if (document.Meta!.Status == "deprecated") {
        ++deprecated;
        continue;
      }

      var body = (JsonObject)document.Body!;
      var id = Text(body["algorithm"]);
      foreach (var vector in List(body, "vectors"))
        foreach (var key in new[] { "input", "output" })
          if (Text(vector!.AsObject()[key]).Length / 2 is var bytes and > MaxInlineBytes)
            problems.Add(Store($"vector of {bytes} bytes must be a vector set", id));
      foreach (var set in List(body, "vectorSets"))
        referenced.Add(Text(set!.AsObject()["file"]));
      entries.Add(Entry(document.Meta.Title, body, targets.GetValueOrDefault(id, [])));
    }

    var present = VectorFiles(catalogDirectory);
    problems.AddRange(present.Where(file => !referenced.Contains(file)).Select(file => Store($"vector file '{file}' is referenced by no entry")));
    problems.AddRange(referenced.Where(file => !present.Contains(file)).Select(file => Store($"vector file '{file}' does not exist")));
    if (problems.Count > 0)
      return new(null, [.. problems]);

    var text = new JsonObject { ["schemaVersion"] = IndexWriter.SchemaVersion, ["entries"] = entries }.ToJsonString();
    var loaded = CatalogLoader.Parse(text, catalogDirectory, this._rules);
    if (loaded.Catalog is not { } catalog)
      return new(null, loaded.Problems);

    var naming = NamingRules.Check(catalog.Entries.Select(entry => entry.Id));
    return naming.IsEmpty
      ? new(IndexWriter.Serialize(catalog.Entries), []) { Entries = catalog.Entries.Length, Deprecated = deprecated }
      : new(null, naming);
  }

  /// <summary>
  /// Why a committed index is not the one a build gives: per entry <c>entry '&lt;id&gt;' is missing from the index</c>,
  /// <c>has no document</c> or <c>differs from its document</c>, in ID order; when the entries agree but the bytes do
  /// not, <c>index is not in canonical form</c>. Empty when the bytes are equal.
  /// </summary>
  /// <param name="built">The index a build gives.</param>
  /// <param name="committed">The bytes on disk, or <see langword="null"/> when there is no file.</param>
  /// <returns>The reasons.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="built"/> is null.</exception>
  public static ImmutableArray<CatalogProblem> Compare(string built, byte[]? committed) {
    ArgumentNullException.ThrowIfNull(built);
    if (committed is null)
      return [Store("index does not exist")];
    if (committed.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(built)))
      return [];

    var expected = ById(JsonNode.Parse(built)!)!;
    Dictionary<string, JsonNode>? actual;
    try {
      actual = JsonNode.Parse(committed) is { } node ? ById(node) : null;
    } catch (JsonException) {
      actual = null;
    }

    if (actual is null)
      return [Store("index is not in canonical form")];

    var reasons = expected.Keys.Union(actual.Keys).Order(StringComparer.Ordinal).Select(id =>
        !actual.TryGetValue(id, out var old) ? $"entry '{id}' is missing from the index"
        : !expected.TryGetValue(id, out var now) ? $"entry '{id}' has no document"
        : JsonNode.DeepEquals(old, now) ? null
        : $"entry '{id}' differs from its document")
      .OfType<string>()
      .Select(reason => Store(reason))
      .ToImmutableArray();
    return reasons.Length > 0 ? reasons : [Store("index is not in canonical form")];
  }

  /// <summary>The entries of an index by ID; <see langword="null"/> when it is not shaped like one.</summary>
  private static Dictionary<string, JsonNode>? ById(JsonNode index) {
    if (index is not JsonObject root || root["entries"] is not JsonArray entries)
      return null;
    var byId = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
    foreach (var entry in entries)
      if (entry is JsonObject value && value["id"] is JsonValue id && id.TryGetValue<string>(out var text))
        byId.TryAdd(text, value);
    return byId;
  }

  private static CatalogProblem Store(string reason, string? entry = null) => new(StoreRule, reason, entry);

  /// <summary>An entry of the index, in the property order of <see cref="CatalogLoader"/>, from the body of a document.</summary>
  private static JsonObject Entry(string title, JsonObject body, JsonArray targets) => new() {
    ["id"] = Text(body["algorithm"]),
    ["title"] = title,
    ["summary"] = Text(body["summary"]),
    ["aliases"] = Copy(List(body, "aliases")),
    ["tags"] = Copy(List(body, "tags")),
    ["source"] = Source(body["source"]!.AsObject()),
    ["alternates"] = new JsonArray([.. List(body, "alternates").Select(alternate => Source(alternate!.AsObject()))]),
    ["exports"] = Copy(List(body, "exports")),
    ["variants"] = new JsonArray([.. List(body, "variants").Select(variant => (JsonNode)new JsonObject {
      ["name"] = Text(variant!["name"]),
      ["parameters"] = new JsonObject(variant["parameters"]!.AsObject().Select(parameter =>
        KeyValuePair.Create(parameter.Key, (JsonNode?)(parameter.Value is JsonValue value && value.TryGetValue<string>(out var text) ? text : parameter.Value?.ToJsonString() ?? "null"))))
    })]),
    ["vectors"] = Copy(List(body, "vectors")),
    ["vectorSets"] = Copy(List(body, "vectorSets")),
    ["determinism"] = Text(body["determinism"]),
    ["exactness"] = Text(body["exactness"]),
    ["licence"] = Text(body["licence"]),
    ["redistribution"] = Text(body["redistribution"]),
    ["obligations"] = Copy(List(body, "obligations")),
    ["targets"] = targets.DeepClone()
  };

  private static JsonObject Source(JsonObject source) => new() {
    ["repository"] = Text(source["repository"]),
    ["commit"] = Text(source["commit"]),
    ["path"] = Text(source["path"]),
    ["language"] = Text(source["language"]),
    ["profile"] = source["profile"] is JsonValue profile && profile.TryGetValue<string>(out var text) ? text : null
  };

  private static IReadOnlyList<JsonNode?> List(JsonObject body, string key) => body[key] is JsonArray array ? [.. array] : [];

  private static JsonArray Copy(IReadOnlyList<JsonNode?> items) => new([.. items.Select(item => item?.DeepClone())]);

  private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

  /// <summary>
  /// The rows of <c>targets.json</c> by ID: <c>language</c>, <c>profile</c> and <c>state</c>, sorted by language and
  /// profile. Rows of several variants for one target collapse to the lowest state, so no variant's state is raised.
  /// </summary>
  private static (Dictionary<string, JsonArray> Rows, string? Problem) Targets(string catalogDirectory) {
    var file = Path.Combine(catalogDirectory, TargetsFile);
    if (!File.Exists(file))
      return ([], null);

    var rows = new Dictionary<string, SortedDictionary<(string Language, string Profile), GateState>>(StringComparer.Ordinal);
    try {
      if (JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is not JsonObject { } root || root["targets"] is not JsonArray targets)
        return ([], $"targets file '{TargetsFile}' has no 'targets' list");
      foreach (var row in targets) {
        if (row is not JsonObject target || Text(target["id"]) is not { Length: > 0 } id || Text(target["language"]) is not { Length: > 0 } language
          || Text(target["profile"]) is not { Length: > 0 } profile || !GateStates.TryParse(Text(target["state"]), out var state))
          return ([], $"targets file '{TargetsFile}' has a row without id, language, profile or a gate state");
        var byTarget = rows.TryGetValue(id, out var existing) ? existing : rows[id] = new(Comparer<(string, string)>.Create((left, right) =>
          string.CompareOrdinal(left.Item1, right.Item1) is var first and not 0 ? first : string.CompareOrdinal(left.Item2, right.Item2)));
        byTarget[(language, profile)] = byTarget.TryGetValue((language, profile), out var other) ? GateStates.Lowest([other, state]) : state;
      }
    } catch (JsonException exception) {
      return ([], $"targets file '{TargetsFile}' is not JSON: {exception.Message}");
    }

    return (rows.ToDictionary(pair => pair.Key, pair => new JsonArray([.. pair.Value.Select(target => (JsonNode)new JsonObject {
      ["language"] = target.Key.Language,
      ["profile"] = target.Key.Profile,
      ["state"] = GateStates.Name(target.Value)
    })]), StringComparer.Ordinal), null);
  }

  /// <summary>Every file under <c>vectors/</c>, relative to the catalogue directory with <c>/</c> separators.</summary>
  private static SortedSet<string> VectorFiles(string catalogDirectory) {
    var folder = Path.Combine(catalogDirectory, VectorsFolder);
    return Directory.Exists(folder)
      ? new(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(catalogDirectory, file).Replace(Path.DirectorySeparatorChar, '/')), StringComparer.Ordinal)
      : new(StringComparer.Ordinal);
  }

}
