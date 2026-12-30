using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Catalog.Import;

/// <summary>A source or an alternate of a catalogue document.</summary>
/// <param name="Repository">The repository.</param>
/// <param name="Commit">The pinned commit.</param>
/// <param name="Path">The file.</param>
/// <param name="Language">The language without the <c>LANGUAGES.</c> prefix.</param>
/// <param name="Profile">The source profile, or <see langword="null"/>.</param>
/// <param name="Licence">The licence; written for an alternate only.</param>
public sealed record DocumentSource(string Repository, string Commit, string Path, string Language, string? Profile, string? Licence);

/// <summary>An inline vector of a catalogue document, its bytes in upper-case hex.</summary>
/// <param name="Export">The export.</param>
/// <param name="Input">The input in hex.</param>
/// <param name="Output">The output in hex.</param>
/// <param name="Origin"><c>upstream</c>, <c>published</c> or <c>independent</c>.</param>
/// <param name="Reference">Where it comes from.</param>
public sealed record DocumentVector(string Export, string Input, string Output, string Origin, string Reference);

/// <summary>A vector set of a catalogue document.</summary>
/// <param name="Export">The export.</param>
/// <param name="File">The vector file, relative to the catalogue directory.</param>
/// <param name="Origin">The origin.</param>
/// <param name="Reference">Where the vectors come from.</param>
public sealed record DocumentVectorSet(string Export, string File, string Origin, string Reference);

/// <summary>An artefact a package redistributes.</summary>
/// <param name="Kind"><c>source</c>, <c>vectors</c>, <c>notice</c> or <c>model</c>.</param>
/// <param name="Path">The file.</param>
public sealed record DocumentArtifact(string Kind, string Path);

/// <summary>
/// A document of <c>spec/catalog/</c> as the importer reads and writes it (#600): the metadata block of the spec
/// validator and the body of the catalogue schema (#50). <see cref="Family"/> is the family that wrote it, kept in the
/// first line of the file; a document written by hand has none.
/// </summary>
public sealed partial record CatalogDocument {

  /// <summary>The family that wrote the document, or <see langword="null"/> for one written by hand.</summary>
  public string? Family { get; init; }

  /// <summary>The descriptor of that family, as it was given.</summary>
  public string? Descriptor { get; init; }

  /// <summary>The metadata: <c>title</c>.</summary>
  public required string Title { get; init; }

  /// <summary>The metadata: <c>version</c>.</summary>
  public int Version { get; init; } = 1;

  /// <summary>The metadata: <c>status</c>.</summary>
  public string Status { get; init; } = "draft";

  /// <summary>The metadata: <c>owner</c>.</summary>
  public required string Owner { get; init; }

  /// <summary>The metadata: <c>issue</c>.</summary>
  public required string Issue { get; init; }

  /// <summary>The metadata: <c>tests</c>.</summary>
  public ImmutableArray<string> Tests { get; init; } = [];

  /// <summary>The metadata: <c>introducedIn</c>.</summary>
  public string IntroducedIn { get; init; } = "P4";

  /// <summary>The metadata: <c>compatibility</c>.</summary>
  public string Compatibility { get; init; } = "none";

  /// <summary>The metadata: <c>reviewedRevision</c>.</summary>
  public int ReviewedRevision { get; init; }

  /// <summary>The metadata: <c>normative</c>.</summary>
  public string Normative { get; init; } = "";

  /// <summary>The catalogue ID.</summary>
  public required string Algorithm { get; init; }

  /// <summary>The aliases.</summary>
  public ImmutableArray<string> Aliases { get; init; } = [];

  /// <summary>The tags.</summary>
  public ImmutableArray<string> Tags { get; init; } = [];

  /// <summary>The summary.</summary>
  public required string Summary { get; init; }

  /// <summary>The source.</summary>
  public required DocumentSource Source { get; init; }

  /// <summary>The alternates.</summary>
  public ImmutableArray<DocumentSource> Alternates { get; init; } = [];

  /// <summary>The exports.</summary>
  public ImmutableArray<Export> Exports { get; init; } = [];

  /// <summary>The variants.</summary>
  public ImmutableArray<Variant> Variants { get; init; } = [];

  /// <summary>The <c>TYPES.</c> and <c>INTRINSICS.</c> documents a translation needs.</summary>
  public ImmutableArray<string> Requires { get; init; } = [];

  /// <summary>The inline vectors.</summary>
  public ImmutableArray<DocumentVector> Vectors { get; init; } = [];

  /// <summary>The vector sets.</summary>
  public ImmutableArray<DocumentVectorSet> VectorSets { get; init; } = [];

  /// <summary>The determinism.</summary>
  public string Determinism { get; init; } = "deterministic";

  /// <summary>The exactness.</summary>
  public string Exactness { get; init; } = "exact";

  /// <summary>The licence.</summary>
  public required string Licence { get; init; }

  /// <summary>The redistribution.</summary>
  public required string Redistribution { get; init; }

  /// <summary>The obligations.</summary>
  public ImmutableArray<DocumentObligation> Obligations { get; init; } = [];

  /// <summary>The artefacts.</summary>
  public ImmutableArray<DocumentArtifact> Artifacts { get; init; } = [];

  /// <summary>The path of a document below the spec root: <c>catalog/&lt;segments&gt;.yaml</c>.</summary>
  /// <param name="id">The ID.</param>
  /// <returns>The path with <c>/</c> separators.</returns>
  public static string PathOf(AlgorithmId id) => "catalog/" + string.Join('/', id.Segments) + ".yaml";

  private static readonly JsonSerializerOptions _json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  [GeneratedRegex("^# Imported by polypiler-tooling catalog import from family '([a-z][a-z0-9-]*)' \\((.*)\\)")]
  private static partial Regex HeaderPattern();

  /// <summary>The document as text: LF line ends, every string double-quoted, the same bytes for the same document.</summary>
  /// <returns>The text.</returns>
  public string Write() {
    var text = new StringBuilder();
    if (this.Family is not null)
      text.Append($"# Imported by polypiler-tooling catalog import from family '{this.Family}' ({this.Descriptor}); edit the descriptor, not this file.\n");
    text.Append($"id: {Quote("CATALOG." + this.Algorithm)}\n");
    text.Append($"title: {Quote(this.Title)}\n");
    text.Append($"version: {this.Version.ToString(CultureInfo.InvariantCulture)}\n");
    text.Append($"status: {this.Status}\n");
    text.Append($"owner: {Quote(this.Owner)}\n");
    text.Append($"issue: {Quote(this.Issue)}\n");
    text.Append($"tests: {List(this.Tests)}\n");
    text.Append($"introducedIn: {Quote(this.IntroducedIn)}\n");
    text.Append($"compatibility: {Quote(this.Compatibility)}\n");
    text.Append($"reviewedRevision: {this.ReviewedRevision.ToString(CultureInfo.InvariantCulture)}\n");
    text.Append($"normative: {Quote(this.Normative)}\n");
    text.Append("spec:\n");
    text.Append($"  algorithm: {Quote(this.Algorithm)}\n");
    text.Append($"  aliases: {List(this.Aliases)}\n");
    text.Append($"  tags: {List(this.Tags)}\n");
    text.Append($"  summary: {Quote(this.Summary)}\n");
    text.Append($"  source: {SourceText(this.Source, false)}\n");
    Items(text, "alternates", this.Alternates.Select(alternate => SourceText(alternate, true)));
    Items(text, "exports", this.Exports.Select(export => $"{{name: {Quote(export.Name)}, signature: {Quote(export.Signature)}}}"));
    Items(text, "variants", this.Variants.Select(variant => $"{{name: {Quote(variant.Name)}, parameters: {{{string.Join(", ", variant.Parameters.Select(pair => $"{Quote(pair.Key)}: {Quote(pair.Value)}"))}}}}}"));
    text.Append($"  requires: {List(this.Requires)}\n");
    Items(text, "vectors", this.Vectors.Select(vector => $"{{export: {Quote(vector.Export)}, input: {Quote(vector.Input)}, output: {Quote(vector.Output)}, origin: {vector.Origin}, reference: {Quote(vector.Reference)}}}"));
    Items(text, "vectorSets", this.VectorSets.Select(set => $"{{export: {Quote(set.Export)}, file: {Quote(set.File)}, origin: {set.Origin}, reference: {Quote(set.Reference)}}}"));
    text.Append($"  determinism: {this.Determinism}\n");
    text.Append($"  exactness: {this.Exactness}\n");
    text.Append($"  licence: {Quote(this.Licence)}\n");
    text.Append($"  redistribution: {this.Redistribution}\n");
    Items(text, "obligations", this.Obligations.Select(obligation => $"{{kind: {Quote(obligation.Kind)}, text: {Quote(obligation.Text)}, appliesTo: {Quote(obligation.AppliesTo)}}}"));
    Items(text, "artifacts", this.Artifacts.Select(artifact => $"{{kind: {artifact.Kind}, path: {Quote(artifact.Path)}}}"));
    return text.ToString();
  }

  private static string Quote(string text) => JsonSerializer.Serialize(text, _json);

  private static string List(IEnumerable<string> items) => $"[{string.Join(", ", items.Select(Quote))}]";

  private static void Items(StringBuilder text, string key, IEnumerable<string> items) {
    var list = items.ToList();
    if (list.Count == 0) {
      text.Append($"  {key}: []\n");
      return;
    }

    text.Append($"  {key}:\n");
    foreach (var item in list)
      text.Append($"    - {item}\n");
  }

  private static string SourceText(DocumentSource source, bool alternate) {
    var parts = new List<string> { $"repository: {Quote(source.Repository)}", $"commit: {Quote(source.Commit)}", $"path: {Quote(source.Path)}", $"language: {Quote("LANGUAGES." + source.Language)}" };
    if (source.Profile is not null)
      parts.Add($"profile: {Quote(source.Profile)}");
    if (alternate)
      parts.Add($"licence: {Quote(source.Licence ?? "")}");
    return $"{{{string.Join(", ", parts)}}}";
  }

  /// <summary>Reads a document, one written by hand included.</summary>
  /// <param name="text">Its text.</param>
  /// <returns>The document.</returns>
  /// <exception cref="FormatException">The text is not a catalogue document.</exception>
  public static CatalogDocument Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var yaml = new YamlStream();
    try {
      yaml.Load(new StringReader(text));
    } catch (YamlException exception) {
      throw new FormatException($"not YAML: {exception.Message}", exception);
    }

    if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root || Child(root, "spec") is not YamlMappingNode body)
      throw new FormatException("expected a spec document with a 'spec' mapping");

    var header = HeaderPattern().Match(text);
    return new() {
      Family = header.Success ? header.Groups[1].Value : null,
      Descriptor = header.Success ? header.Groups[2].Value : null,
      Title = Required(root, "title"),
      Version = Number(root, "version", 1),
      Status = Optional(root, "status") ?? "draft",
      Owner = Required(root, "owner"),
      Issue = Required(root, "issue"),
      Tests = Strings(root, "tests"),
      IntroducedIn = Optional(root, "introducedIn") ?? "P4",
      Compatibility = Optional(root, "compatibility") ?? "none",
      ReviewedRevision = Number(root, "reviewedRevision", 0),
      Normative = Optional(root, "normative") ?? "",
      Algorithm = Required(body, "algorithm"),
      Aliases = Strings(body, "aliases"),
      Tags = Strings(body, "tags"),
      Summary = Required(body, "summary"),
      Source = ReadSource(Child(body, "source")) ?? throw new FormatException("'spec.source' is missing"),
      Alternates = [.. Mappings(body, "alternates").Select(item => ReadSource(item)!)],
      Exports = [.. Mappings(body, "exports").Select(item => new Export(Required(item, "name"), Required(item, "signature")))],
      Variants = [.. Mappings(body, "variants").Select(item => new Variant(Required(item, "name"),
        (Child(item, "parameters") as YamlMappingNode)?.Children.ToImmutableSortedDictionary(pair => Scalar(pair.Key), pair => Scalar(pair.Value), StringComparer.Ordinal)
          ?? ImmutableSortedDictionary<string, string>.Empty.WithComparers(StringComparer.Ordinal)))],
      Requires = Strings(body, "requires"),
      Vectors = [.. Mappings(body, "vectors").Select(item => new DocumentVector(Required(item, "export"), (Optional(item, "input") ?? "").ToUpperInvariant(), (Optional(item, "output") ?? "").ToUpperInvariant(), Required(item, "origin"), Required(item, "reference")))],
      VectorSets = [.. Mappings(body, "vectorSets").Select(item => new DocumentVectorSet(Required(item, "export"), Required(item, "file"), Required(item, "origin"), Required(item, "reference")))],
      Determinism = Optional(body, "determinism") ?? "deterministic",
      Exactness = Optional(body, "exactness") ?? "exact",
      Licence = Required(body, "licence"),
      Redistribution = Required(body, "redistribution"),
      Obligations = [.. Mappings(body, "obligations").Select(item => new DocumentObligation(Required(item, "kind"), Required(item, "text"), Required(item, "appliesTo")))],
      Artifacts = [.. Mappings(body, "artifacts").Select(item => new DocumentArtifact(Required(item, "kind"), Required(item, "path")))]
    };
  }

  private static YamlNode? Child(YamlMappingNode mapping, string key) => mapping.Children.TryGetValue(new YamlScalarNode(key), out var node) ? node : null;

  private static string Scalar(YamlNode node) => node is YamlScalarNode { Value: { } value } ? value : throw new FormatException("expected a scalar");

  private static string? Optional(YamlMappingNode mapping, string key) => Child(mapping, key) is { } node ? Scalar(node) : null;

  private static string Required(YamlMappingNode mapping, string key) => Optional(mapping, key) ?? throw new FormatException($"'{key}' is missing");

  private static int Number(YamlMappingNode mapping, string key, int fallback)
    => Optional(mapping, key) is { } text ? int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : throw new FormatException($"'{key}' is not a number") : fallback;

  private static ImmutableArray<string> Strings(YamlMappingNode mapping, string key)
    => Child(mapping, key) switch {
      null => [],
      YamlSequenceNode sequence => [.. sequence.Children.Select(Scalar)],
      _ => throw new FormatException($"'{key}' is not a list")
    };

  private static IEnumerable<YamlMappingNode> Mappings(YamlMappingNode mapping, string key)
    => Child(mapping, key) switch {
      null => [],
      YamlSequenceNode sequence => sequence.Children.Select(item => item as YamlMappingNode ?? throw new FormatException($"'{key}' holds an item that is not a mapping")),
      _ => throw new FormatException($"'{key}' is not a list")
    };

  private static DocumentSource? ReadSource(YamlNode? node) {
    if (node is not YamlMappingNode source)
      return null;
    var language = Required(source, "language");
    return new(Required(source, "repository"), Required(source, "commit"), Required(source, "path"),
      language.StartsWith("LANGUAGES.", StringComparison.Ordinal) ? language["LANGUAGES.".Length..] : language, Optional(source, "profile"), Optional(source, "licence"));
  }

}
