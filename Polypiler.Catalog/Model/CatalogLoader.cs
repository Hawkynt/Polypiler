using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Polypiler.Core.Verification.Gates;
using Polypiler.Core.Verification.Images;
using VerificationVectorFile = Polypiler.Core.Verification.Oracles.VectorFile;

namespace Polypiler.Catalog;

/// <summary>What <see cref="CatalogLoader.Load"/> found: the catalogue, or the problems that keep it from loading.</summary>
/// <param name="Catalog">The catalogue; <see langword="null"/> when there is any problem.</param>
/// <param name="Problems">The problems in the order they were found.</param>
public sealed record CatalogLoadResult(Catalog? Catalog, ImmutableArray<CatalogProblem> Problems);

/// <summary>
/// Reads a catalogue directory (#291): its <c>index.json</c> and the vector files it names. Loading is read-only,
/// culture-independent and offline; an entry with any problem is never accepted, and a catalogue with any problem is
/// not loaded. The rules: <c>index-format</c>, <c>id-grammar</c>, <c>unique-id</c>, <c>alias-collision</c>,
/// <c>use-requires-blocked</c>, <c>gpl-needs-notice</c>, <c>obligation-missing</c>, <c>vector-set-missing</c>,
/// <c>export-unknown</c>, <c>alternate-is-source</c>.
/// </summary>
public static class CatalogLoader {

  /// <summary>The index file of a catalogue directory.</summary>
  public const string IndexFile = "index.json";

  /// <summary>The label of everything derived from an entry that cannot be satisfied without the GPL.</summary>
  public const string GplLabel = "GPL-3.0-or-later";

  private static readonly string[] _rootKeys = ["schemaVersion", "entries"];
  private static readonly string[] _entryKeys = ["id", "title", "summary", "aliases", "tags", "source", "alternates", "exports", "variants", "vectors", "vectorSets", "determinism", "exactness", "licence", "redistribution", "obligations", "targets"];
  private static readonly string[] _sourceKeys = ["repository", "commit", "path", "language", "profile"];

  /// <summary>Loads a catalogue.</summary>
  /// <param name="path">The catalogue directory or its <c>index.json</c>.</param>
  /// <param name="rules">The licence policy the source use and the output licence are computed with.</param>
  /// <returns>The catalogue or its problems.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public static CatalogLoadResult Load(string path, ILicenceRules rules) {
    ArgumentNullException.ThrowIfNull(path);
    ArgumentNullException.ThrowIfNull(rules);
    var full = Path.GetFullPath(path);
    var (directory, index) = Directory.Exists(full) ? (full, Path.Combine(full, IndexFile)) : (Path.GetDirectoryName(full)!, full);
    string text;
    try {
      text = File.ReadAllText(index, Encoding.UTF8);
    } catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) {
      return Failed(new("index-format", $"catalogue index '{index}' not found", null));
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return Failed(new("index-format", $"catalogue index '{index}' cannot be read: {exception.Message}", null));
    }

    return Parse(text, directory, rules);
  }

  /// <summary>Loads a catalogue whose index is given as text; the vector files it names are read from a directory.</summary>
  /// <param name="text">The text of <c>index.json</c>.</param>
  /// <param name="directory">The catalogue directory the vector set files are relative to.</param>
  /// <param name="rules">The licence policy the source use and the output licence are computed with.</param>
  /// <returns>The catalogue or its problems.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public static CatalogLoadResult Parse(string text, string directory, ILicenceRules rules) {
    ArgumentNullException.ThrowIfNull(text);
    ArgumentNullException.ThrowIfNull(directory);
    ArgumentNullException.ThrowIfNull(rules);
    directory = Path.GetFullPath(directory);
    JsonDocument document;
    try {
      document = JsonDocument.Parse(text);
    } catch (JsonException exception) {
      return Failed(new("index-format", $"not JSON: {exception.Message}", null));
    }

    using (document) {
      var problems = new List<CatalogProblem>();
      var entries = new List<CatalogEntry>();
      try {
        var root = Shape(document.RootElement, "$", _rootKeys);
        if (root.GetProperty("schemaVersion") is not { ValueKind: JsonValueKind.Number } version || !version.TryGetInt32(out var number) || number != 1)
          throw new IndexFormatException($"$.schemaVersion: {root.GetProperty("schemaVersion").GetRawText()} is not the supported schema version 1");

        var list = Array(root, "entries", "$");
        for (var position = 0; position < list.Count; ++position) {
          var element = list[position];
          var rawId = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("id", out var idProperty) && idProperty.ValueKind == JsonValueKind.String ? idProperty.GetString() : null;
          try {
            if (Entry(element, $"$.entries[{position}]", rules, problems) is { } entry)
              entries.Add(entry);
          } catch (IndexFormatException exception) {
            problems.Add(new("index-format", exception.Message, rawId));
          }
        }
      } catch (IndexFormatException exception) {
        return Failed(new("index-format", exception.Message, null));
      }

      entries.Sort((left, right) => left.Id.CompareTo(right.Id));
      Check(entries, directory, problems);
      return problems.Count > 0 ? new(null, [.. problems]) : new(new Catalog(directory, [.. entries]), []);
    }
  }

  private static CatalogLoadResult Failed(CatalogProblem problem) => new(null, [problem]);

  /// <summary>A broken shape of the index: the entry, or the catalogue, is not read further.</summary>
  private sealed class IndexFormatException(string message) : Exception(message);

  private static CatalogEntry? Entry(JsonElement element, string at, ILicenceRules rules, List<CatalogProblem> problems) {
    var entry = Shape(element, at, _entryKeys);
    var rawId = String(entry, "id", at);
    if (!AlgorithmId.TryParse(rawId, out var id)) {
      problems.Add(new("id-grammar", $"'{rawId}' is no algorithm ID: 2 to 8 segments of [a-z][a-z0-9-]* joined by '.', at most {AlgorithmId.MaxLength} characters", rawId));
      return null;
    }

    var licence = String(entry, "licence", at);
    var standing = rules.Standing(licence);
    var use = standing switch {
      LicenceStanding.Allowed => SourceUse.Translate,
      LicenceStanding.ReferenceOnly => SourceUse.ReferenceOnly,
      _ => SourceUse.None
    };
    var output = standing == LicenceStanding.Allowed && rules.RequiresGpl(licence) ? GplLabel : licence;

    return new(
      id,
      String(entry, "title", at),
      String(entry, "summary", at),
      [.. Array(entry, "aliases", at).Select((item, index) => Text(item, $"{at}.aliases[{index}]"))],
      [.. Array(entry, "tags", at).Select((item, index) => Text(item, $"{at}.tags[{index}]"))],
      Source(entry.GetProperty("source"), $"{at}.source"),
      [.. Array(entry, "alternates", at).Select((item, index) => Source(item, $"{at}.alternates[{index}]"))],
      [.. Objects(entry, "exports", at, ["name", "signature"]).Select(item => new Export(String(item.Value, "name", item.At), String(item.Value, "signature", item.At)))],
      [.. Objects(entry, "variants", at, ["name", "parameters"]).Select(item => new Variant(String(item.Value, "name", item.At), Parameters(item.Value, item.At)))],
      [.. Objects(entry, "vectors", at, ["export", "input", "output", "origin", "reference"]).Select(item => new TestVector(
        String(item.Value, "export", item.At), Hex(item.Value, "input", item.At), Hex(item.Value, "output", item.At), Origin(item.Value, item.At), String(item.Value, "reference", item.At)))],
      [.. Objects(entry, "vectorSets", at, ["export", "file", "origin", "reference"]).Select(item => new VectorSet(
        String(item.Value, "export", item.At), String(item.Value, "file", item.At), Origin(item.Value, item.At), String(item.Value, "reference", item.At)))],
      Choice(entry, "determinism", at, ("deterministic", Determinism.Deterministic), ("seeded", Determinism.Seeded), ("nondeterministic", Determinism.Nondeterministic)),
      Choice(entry, "exactness", at, ("exact", Exactness.Exact), ("tolerance", Exactness.Tolerance)),
      licence,
      Choice(entry, "redistribution", at, ("allowed", Redistribution.Allowed), ("notice-required", Redistribution.NoticeRequired), ("blocked", Redistribution.Blocked)),
      [.. Objects(entry, "obligations", at, ["kind", "text", "appliesTo"]).Select(item => new LicenceObligation(
        Choice(item.Value, "kind", item.At, ("notice", ObligationKind.Notice), ("attribution", ObligationKind.Attribution), ("source-offer", ObligationKind.SourceOffer),
          ("no-redistribution", ObligationKind.NoRedistribution), ("research-only", ObligationKind.ResearchOnly)),
        String(item.Value, "text", item.At), String(item.Value, "appliesTo", item.At)))],
      use,
      output,
      [.. Objects(entry, "targets", at, ["language", "profile", "state"]).Select(item => new TargetState(String(item.Value, "language", item.At), String(item.Value, "profile", item.At), State(item.Value, item.At)))]);
  }

  /// <summary>The rules across the entries that were read.</summary>
  private static void Check(List<CatalogEntry> entries, string directory, List<CatalogProblem> problems) {
    var seen = new HashSet<AlgorithmId>();
    foreach (var entry in entries)
      if (!seen.Add(entry.Id))
        problems.Add(new("unique-id", $"the ID '{entry.Id}' is defined more than once", entry.Id.Value));

    foreach (var entry in entries) {
      var id = entry.Id.Value;
      foreach (var alias in entry.Aliases) {
        var key = Normalize(alias);
        var other = entries.FirstOrDefault(candidate => candidate.Id != entry.Id && (Normalize(candidate.Id.Name) == key || candidate.Aliases.Any(item => Normalize(item) == key)));
        if (other is not null)
          problems.Add(new("alias-collision", $"alias '{alias}' collides with entry '{other.Id}' as '{key}'", id));
      }

      if (entry.SourceUse != SourceUse.Translate && entry.Redistribution != Redistribution.Blocked)
        problems.Add(new("use-requires-blocked", $"licence '{entry.Licence}' permits source use '{Kebab(entry.SourceUse)}' only, so redistribution must be 'blocked', not '{Kebab(entry.Redistribution)}'", id));
      if (entry.OutputLicence == GplLabel && entry.Redistribution == Redistribution.Allowed)
        problems.Add(new("gpl-needs-notice", $"everything derived from licence '{entry.Licence}' carries {GplLabel}, so redistribution must be 'notice-required', not 'allowed'", id));
      if (entry.Redistribution == Redistribution.NoticeRequired && !entry.Obligations.Any(obligation => obligation.Kind is ObligationKind.Notice or ObligationKind.Attribution))
        problems.Add(new("obligation-missing", "redistribution 'notice-required' needs an obligation of kind 'notice' or 'attribution'", id));

      var exports = entry.Exports.Select(export => export.Name).ToHashSet(StringComparer.Ordinal);
      foreach (var name in entry.Vectors.Select(vector => vector.Export).Concat(entry.VectorSets.Select(set => set.Export)).Distinct(StringComparer.Ordinal).Where(name => !exports.Contains(name)))
        problems.Add(new("export-unknown", $"a vector names export '{name}', declared exports are {(exports.Count == 0 ? "none" : string.Join(", ", exports.Order(StringComparer.Ordinal)))}", id));

      foreach (var set in entry.VectorSets)
        if (VectorSetProblem(directory, set, entry.Id) is { } problem)
          problems.Add(new("vector-set-missing", problem, id));

      foreach (var alternate in entry.Alternates.Where(alternate => alternate == entry.Source))
        problems.Add(new("alternate-is-source", $"alternate {alternate.Repository}@{alternate.Commit}:{alternate.Path} is the source itself", id));
    }
  }

  private static string? VectorSetProblem(string directory, VectorSet set, AlgorithmId id) {
    var file = Catalog.InDirectory(directory, set.File);
    if (!File.Exists(file))
      return $"vector set '{set.File}' not found";

    VerificationVectorFile loaded;
    try {
      loaded = VerificationVectorFile.Load(file);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or ImageException) {
      return $"vector set '{set.File}' cannot be read: {exception.Message}";
    }

    var expected = "catalog." + id.Value;
    return loaded.Fixture == expected ? null : $"vector set '{set.File}' is fixture '{loaded.Fixture}', expected '{expected}'";
  }

  /// <summary>An alias or a name as it is compared: lower-cased with the invariant culture, letters and digits only.</summary>
  internal static string Normalize(string text) => string.Concat(text.ToLowerInvariant().Where(char.IsLetterOrDigit));

  private static string Kebab(SourceUse use) => use == SourceUse.ReferenceOnly ? "reference-only" : use.ToString().ToLowerInvariant();

  private static string Kebab(Redistribution redistribution) => redistribution == Redistribution.NoticeRequired ? "notice-required" : redistribution.ToString().ToLowerInvariant();

  /// <summary>An object with exactly the given properties.</summary>
  private static JsonElement Shape(JsonElement element, string at, IReadOnlyCollection<string> keys) {
    if (element.ValueKind != JsonValueKind.Object)
      throw new IndexFormatException($"{at}: expected an object, found {Kind(element)}");
    foreach (var property in element.EnumerateObject())
      if (!keys.Contains(property.Name))
        throw new IndexFormatException($"{at}: unknown property '{property.Name}'");
    foreach (var key in keys)
      if (!element.TryGetProperty(key, out _))
        throw new IndexFormatException($"{at}: missing property '{key}'");
    return element;
  }

  private static string Kind(JsonElement element) => element.ValueKind.ToString().ToLowerInvariant();

  private static string String(JsonElement element, string key, string at) => Text(element.GetProperty(key), $"{at}.{key}");

  private static string Text(JsonElement element, string at)
    => element.ValueKind == JsonValueKind.String ? element.GetString()! : throw new IndexFormatException($"{at}: expected a string, found {Kind(element)}");

  private static List<JsonElement> Array(JsonElement element, string key, string at) {
    var value = element.GetProperty(key);
    return value.ValueKind == JsonValueKind.Array ? [.. value.EnumerateArray()] : throw new IndexFormatException($"{at}.{key}: expected an array, found {Kind(value)}");
  }

  private static IEnumerable<(JsonElement Value, string At)> Objects(JsonElement element, string key, string at, string[] keys)
    => Array(element, key, at).Select((item, index) => (Shape(item, $"{at}.{key}[{index}]", keys), $"{at}.{key}[{index}]")).ToList();

  private static SourceArtifact Source(JsonElement element, string at) {
    Shape(element, at, _sourceKeys);
    var profile = element.GetProperty("profile");
    return new(String(element, "repository", at), String(element, "commit", at), String(element, "path", at), String(element, "language", at),
      profile.ValueKind == JsonValueKind.Null ? null : Text(profile, $"{at}.profile"));
  }

  private static ImmutableSortedDictionary<string, string> Parameters(JsonElement element, string at) {
    var parameters = element.GetProperty("parameters");
    if (parameters.ValueKind != JsonValueKind.Object)
      throw new IndexFormatException($"{at}.parameters: expected an object, found {Kind(parameters)}");
    return parameters.EnumerateObject().ToImmutableSortedDictionary(property => property.Name, property => Text(property.Value, $"{at}.parameters.{property.Name}"), StringComparer.Ordinal);
  }

  private static byte[] Hex(JsonElement element, string key, string at) {
    var text = String(element, key, at);
    if (text.Length % 2 != 0 || !text.All(char.IsAsciiHexDigit))
      throw new IndexFormatException($"{at}.{key}: '{text}' is not hex bytes");
    return Convert.FromHexString(text);
  }

  private static VectorOrigin Origin(JsonElement element, string at)
    => Choice(element, "origin", at, ("upstream", VectorOrigin.Upstream), ("published", VectorOrigin.Published), ("independent", VectorOrigin.Independent));

  private static GateState State(JsonElement element, string at) {
    var text = String(element, "state", at);
    return GateStates.TryParse(text, out var state) ? state : throw new IndexFormatException($"{at}.state: '{text}' is no gate state");
  }

  private static T Choice<T>(JsonElement element, string key, string at, params (string Name, T Value)[] choices) {
    var text = String(element, key, at);
    foreach (var (name, value) in choices)
      if (name == text)
        return value;
    throw new IndexFormatException($"{at}.{key}: '{text}' is not one of {string.Join(", ", choices.Select(choice => choice.Name))}");
  }

}
