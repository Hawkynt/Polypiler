using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Polypiler.Core;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tooling.Spec.Families;

/// <summary>
/// The family <c>catalog</c> (#50): one algorithm of the catalogue in
/// <c>spec/catalog/&lt;segment&gt;/…/&lt;name&gt;.yaml</c>, ID <c>CATALOG.&lt;segment&gt;.….&lt;name&gt;</c>,
/// with its pinned upstream source, its exports, its test vectors and their origin (PRD §11.2), its
/// licence and what a generated package may redistribute.
/// </summary>
public sealed partial class CatalogSpecFamily : ISpecFamily {

  private const string Extension = ".yaml";

  /// <summary>The fewest segments of an algorithm ID.</summary>
  public const int MinSegments = 2;

  /// <summary>The most segments of an algorithm ID.</summary>
  public const int MaxSegments = 8;

  /// <summary>The obligation an entry under a strong-copyleft licence must carry: whatever is generated from it is GPL.</summary>
  public const string OutputLicence = "output-licence";

  private static readonly ConditionalWeakTable<SpecTree, Pins> _pins = [];

  private static readonly ConditionalWeakTable<SpecTree, Policy> _policies = [];

  /// <inheritdoc />
  public string Folder => "catalog";

  /// <inheritdoc />
  public string SchemaPath => "spec/schemas/catalog.schema.json";

  [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
  private static partial Regex Segment();

  /// <summary>
  /// The rules, in this order: <c>layout</c> (and nothing else when it fails), the references of
  /// <c>source.language</c> and <c>requires</c> (<c>PLY0043</c>), <c>pin-matches-corpus</c>,
  /// <c>blocked-has-no-artifacts</c>, <c>notice-listed</c>, <c>vector-export-known</c>,
  /// <c>independent-vector</c>, <c>copyleft-obligation</c> and <c>unique-algorithm</c>.
  /// </summary>
  /// <param name="document">The document, whose body conforms to the schema.</param>
  /// <param name="tree">The tree the other entries, the corpus manifest and the licence policy are found in.</param>
  /// <returns>What is wrong.</returns>
  public IEnumerable<Diagnostic> Check(SpecDocument document, SpecTree tree) {
    ArgumentNullException.ThrowIfNull(document);
    ArgumentNullException.ThrowIfNull(tree);
    var body = (JsonObject)document.Body!;
    var layout = Layout(document, body).ToList();
    return layout.Count > 0 ? layout : Rules(document, body, tree);
  }

  private static IEnumerable<Diagnostic> Rules(SpecDocument document, JsonObject body, SpecTree tree) {
    if (tree.Resolve(document, "/spec/source/language", Text(body["source"]!["language"])!) is { } language)
      yield return language;

    var requires = Array(body, "requires");
    for (var index = 0; index < requires.Count; ++index)
      if (tree.Resolve(document, $"/spec/requires/{index}", Text(requires[index])!) is { } broken)
        yield return broken;

    foreach (var problem in PinMatchesCorpus(document, body, tree)
      .Concat(Redistribution(document, body))
      .Concat(VectorExportKnown(document, body))
      .Concat(IndependentVector(document, body))
      .Concat(CopyleftObligation(document, body, tree))
      .Concat(UniqueAlgorithm(document, body, tree)))
      yield return problem;
  }

  /// <summary>Rule <c>layout</c>: the path has 2 to 8 segments, each a lower-case name; the ID and the algorithm follow from it.</summary>
  private static IEnumerable<Diagnostic> Layout(SpecDocument document, JsonObject body) {
    var parts = document.Path.Split('/');
    // The tree holds only *.yaml files, so the last segment is the file name without its extension.
    var segments = parts.Skip(1).Select((part, index) => index == parts.Length - 2 ? Path.GetFileNameWithoutExtension(part) : part).ToArray();

    var path = "spec/" + document.Path;
    if (segments.Length is < MinSegments or > MaxSegments || !segments.All(Segment().IsMatch)) {
      yield return SpecDiagnostics.Rule(document, "/id", $"path {path} is not catalog/<segment>/.../<name>{Extension} with {MinSegments} to {MaxSegments} lower-case segments", "layout");
      yield break;
    }

    var algorithm = string.Join('.', segments);
    if (document.Meta!.Id != "CATALOG." + algorithm)
      yield return SpecDiagnostics.Rule(document, "/id", $"id '{document.Meta.Id}' does not match path {path}, expected 'CATALOG.{algorithm}'", "layout");
    if (Text(body["algorithm"]) is var declared && declared != algorithm)
      yield return SpecDiagnostics.Rule(document, "/spec/algorithm", $"algorithm '{declared}' does not match path {path}", "layout");
  }

  /// <summary>Rule <c>pin-matches-corpus</c>: the source and every alternate name a repository of the corpus manifest at its pin.</summary>
  private static IEnumerable<Diagnostic> PinMatchesCorpus(SpecDocument document, JsonObject body, SpecTree tree) {
    var pins = _pins.GetValue(tree, Pins.Load);
    var sources = new List<(string Pointer, JsonObject Source)> { ("/spec/source", (JsonObject)body["source"]!) };
    var alternates = Array(body, "alternates");
    for (var index = 0; index < alternates.Count; ++index)
      sources.Add(($"/spec/alternates/{index}", (JsonObject)alternates[index]!));

    foreach (var (pointer, source) in sources) {
      var (repository, commit) = (Text(source["repository"])!, Text(source["commit"])!);
      if (pins.Problem is { } problem)
        yield return SpecDiagnostics.Rule(document, $"{pointer}/commit", $"the pin of {repository} cannot be checked: {problem}", "pin-matches-corpus");
      else if (!pins.Commits.TryGetValue(repository, out var pin))
        yield return SpecDiagnostics.Rule(document, $"{pointer}/repository", $"repository {repository} is not listed in {CorpusManifest.RepositoryPath}", "pin-matches-corpus");
      else if (commit != pin)
        yield return SpecDiagnostics.Rule(document, $"{pointer}/commit", $"commit {commit} is not the pin of {repository} in {CorpusManifest.RepositoryPath}", "pin-matches-corpus");
    }
  }

  /// <summary>Rules <c>blocked-has-no-artifacts</c> and <c>notice-listed</c>.</summary>
  private static IEnumerable<Diagnostic> Redistribution(SpecDocument document, JsonObject body) {
    var redistribution = Text(body["redistribution"]);
    var artifacts = Array(body, "artifacts");
    if (redistribution == "blocked" && artifacts.Count > 0)
      yield return SpecDiagnostics.Rule(document, "/spec/artifacts", $"redistribution is blocked but {artifacts.Count} {(artifacts.Count == 1 ? "artifact is" : "artifacts are")} listed", "blocked-has-no-artifacts");
    if (redistribution == "notice-required" && !artifacts.Any(artifact => Text(artifact!["kind"]) == "notice"))
      yield return SpecDiagnostics.Rule(document, "/spec/artifacts", "redistribution 'notice-required' needs an artifact of kind 'notice'", "notice-listed");
  }

  /// <summary>Rule <c>vector-export-known</c>: every vector and vector set names a declared export.</summary>
  private static IEnumerable<Diagnostic> VectorExportKnown(SpecDocument document, JsonObject body) {
    var exports = Array(body, "exports").Select(export => Text(export!["name"])!).ToList();
    foreach (var key in new[] { "vectors", "vectorSets" }) {
      var entries = Array(body, key);
      for (var index = 0; index < entries.Count; ++index)
        if (Text(entries[index]!["export"]) is var name && !exports.Contains(name!))
          yield return SpecDiagnostics.Rule(document, $"/spec/{key}/{index}/export", $"{key}[{index}] names export '{name}', declared exports are {string.Join(", ", exports)}", "vector-export-known");
    }
  }

  /// <summary>Rule <c>independent-vector</c>: a normative entry has a vector or vector set of origin <c>published</c> or <c>independent</c> (PRD §11.2).</summary>
  private static IEnumerable<Diagnostic> IndependentVector(SpecDocument document, JsonObject body) {
    if (document.Meta!.Status != "normative")
      yield break;

    var origins = Array(body, "vectors").Concat(Array(body, "vectorSets")).Select(vector => Text(vector!["origin"])).ToList();
    if (!origins.Any(origin => origin is "published" or "independent"))
      yield return SpecDiagnostics.Rule(document, "/spec/vectors", $"all {origins.Count} vectors are of origin 'upstream'; a normative entry needs a published or independent one", "independent-vector");
  }

  /// <summary>
  /// Rule <c>copyleft-obligation</c>: an entry whose licence holds a strong-copyleft identifier the policy
  /// allows (#1116) carries the obligation <c>output-licence</c> <c>GPL-3.0-or-later</c>; one whose licence
  /// holds a reference-only identifier is blocked from redistribution.
  /// </summary>
  private static IEnumerable<Diagnostic> CopyleftObligation(SpecDocument document, JsonObject body, SpecTree tree) {
    var licence = Text(body["licence"])!;
    var policy = _policies.GetValue(tree, Policy.Load);
    if (policy.Problem is { } problem) {
      yield return SpecDiagnostics.Rule(document, "/spec/licence", $"licence '{licence}' cannot be checked: {problem}", "copyleft-obligation");
      yield break;
    }

    var (expression, failure) = Parse(licence);
    if (expression is null) {
      yield return SpecDiagnostics.Rule(document, "/spec/licence", $"licence '{licence}' is not an SPDX expression: {failure}", "copyleft-obligation");
      yield break;
    }

    var identifiers = expression.Licences.Distinct(StringComparer.Ordinal).ToList();
    var referenceOnly = identifiers.FirstOrDefault(identifier => policy.Rules!.StatusOf(identifier, LicenceMode.Corpus) == LicenceStatus.ReferenceOnly);
    if (referenceOnly is not null && Text(body["redistribution"]) != "blocked")
      yield return SpecDiagnostics.Rule(document, "/spec/redistribution", $"licence '{referenceOnly}' is reference-only and requires redistribution 'blocked'", "copyleft-obligation");

    var strong = identifiers.FirstOrDefault(identifier => LicenceClasses.Of(identifier, policy.Rules!) == LicenceClass.StrongCopyleft);
    var labelled = Array(body, "obligations").Any(obligation => Text(obligation!["kind"]) == OutputLicence && Text(obligation["text"]) == LicenceClasses.StrongLabel);
    if (strong is not null && !labelled)
      yield return SpecDiagnostics.Rule(document, "/spec/licence", $"licence '{strong}' requires the obligation {OutputLicence} {LicenceClasses.StrongLabel}", "copyleft-obligation");
  }

  private static (SpdxExpression? Expression, string? Failure) Parse(string licence) {
    try {
      return (SpdxExpression.Parse(licence), null);
    } catch (FormatException exception) {
      return (null, exception.Message);
    }
  }

  /// <summary>
  /// Rule <c>unique-algorithm</c>: no earlier entry in path order has this entry's algorithm or one of its
  /// aliases as its own algorithm or alias. Two algorithms alone cannot collide - <c>layout</c> makes each
  /// its path - so the rule finds an alias that shadows an algorithm, or two entries claiming one alias.
  /// </summary>
  private static IEnumerable<Diagnostic> UniqueAlgorithm(SpecDocument document, JsonObject body, SpecTree tree) {
    var earlier = tree.Documents
      .Where(other => other.Family == document.Family && string.CompareOrdinal(other.Path, document.Path) < 0 && other.Body is JsonObject)
      .SelectMany(other => Keys((JsonObject)other.Body!).Select(key => (Key: key.Name, other.Id)))
      .GroupBy(entry => entry.Key, StringComparer.Ordinal)
      .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.Ordinal);
    foreach (var (key, pointer, kind) in Keys(body))
      if (earlier.TryGetValue(key, out var first))
        yield return SpecDiagnostics.Rule(document, pointer, $"{kind} '{key}' is already defined by {first}", "unique-algorithm");
  }

  /// <summary>The names an entry may be found by: its algorithm, then its aliases.</summary>
  private static IEnumerable<(string Name, string Pointer, string Kind)> Keys(JsonObject body) {
    if (Text(body["algorithm"]) is { } algorithm)
      yield return (algorithm, "/spec/algorithm", "algorithm");

    var aliases = Array(body, "aliases");
    for (var index = 0; index < aliases.Count; ++index)
      if (Text(aliases[index]) is { } alias)
        yield return (alias, $"/spec/aliases/{index}", "alias");
  }

  private static IReadOnlyList<JsonNode?> Array(JsonObject body, string key) => body[key] is JsonArray array ? [.. array] : [];

  private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

  /// <summary>The pins of <c>tooling/corpus/corpus.yaml</c> below the repository root of a tree, read once per tree.</summary>
  private sealed record Pins(IReadOnlyDictionary<string, string> Commits, string? Problem) {

    public static Pins Load(SpecTree tree) {
      var path = Path.Combine(tree.RepositoryRoot, CorpusManifest.RepositoryPath);
      try {
        return new(CorpusManifest.Load(path).Repositories.ToDictionary(repository => repository.Name, repository => repository.Commit, StringComparer.Ordinal), null);
      } catch (CorpusException exception) {
        return new(new Dictionary<string, string>(), $"{CorpusManifest.RepositoryPath} is not a valid corpus manifest ({exception.Diagnostics[0].Message})");
      }
    }

  }

  /// <summary>The licence policy below the repository root of a tree, read once per tree.</summary>
  private sealed record Policy(LicencePolicy? Rules, string? Problem) {

    public static Policy Load(SpecTree tree) {
      try {
        return new(LicencePolicy.Load(Path.Combine(tree.RepositoryRoot, LicencePolicy.RepositoryPath)), null);
      } catch (CorpusException exception) {
        return new(null, $"{LicencePolicy.RepositoryPath} is not a valid licence policy ({exception.Diagnostics[0].Message})");
      }
    }

  }

}
