using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Catalog.Import;

/// <summary>A family descriptor that does not follow <c>spec/schemas/catalog-family.schema.json</c>; reported as <c>PLY0040</c>.</summary>
/// <param name="pointer">Where, as a JSON pointer into the descriptor.</param>
/// <param name="reason">What is wrong.</param>
public sealed class FamilyDescriptorException(string pointer, string reason) : Exception($"{pointer}: {reason}") {

  /// <summary>Where, as a JSON pointer into the descriptor.</summary>
  public string Pointer { get; } = pointer;

  /// <summary>What is wrong.</summary>
  public string Reason { get; } = reason;

}

/// <summary>
/// Reads a family descriptor (#600) strictly: every key known, every required key present, every value of its type
/// and pattern, as <c>spec/schemas/catalog-family.schema.json</c> states.
/// </summary>
public static partial class FamilyDescriptorLoader {

  private static readonly string[] _rootKeys = ["schema", "family", "repository", "issue", "take", "entries"];
  private static readonly string[] _entryKeys = ["id", "title", "aliases", "tags", "summary", "path", "language", "profile", "exports", "variants", "determinism", "exactness", "obligations", "merge", "status", "vectors", "requires"];
  private static readonly string[] _blockKeys = ["extractor", "export", "protocol", "onMismatch", "algorithm", "toolchain", "command", "inputs", "implementation", "reference", "values"];

  /// <summary>The keys each extractor needs besides <c>extractor</c> and <c>export</c>, and the ones it allows.</summary>
  private static readonly Dictionary<string, (string[] Required, string[] Allowed)> _extractorKeys = new(StringComparer.Ordinal) {
    [CipherNodeExtractor.ExtractorName] = (["algorithm"], ["algorithm"]),
    [ReferenceRunExtractor.ExtractorName] = (["toolchain", "command", "inputs", "implementation"], ["toolchain", "command", "inputs", "implementation"]),
    [PublishedExtractor.ExtractorName] = (["reference", "values"], ["reference", "values"])
  };

  /// <summary>Reads a descriptor file.</summary>
  /// <param name="path">The file.</param>
  /// <param name="shown">How the file is named in the descriptor, with <c>/</c> separators.</param>
  /// <returns>The descriptor.</returns>
  /// <exception cref="FamilyDescriptorException">The file is not a descriptor.</exception>
  /// <exception cref="IOException">The file cannot be read.</exception>
  public static FamilyDescriptor Load(string path, string shown) => Parse(File.ReadAllText(path), shown);

  /// <summary>Reads a descriptor.</summary>
  /// <param name="text">Its text.</param>
  /// <param name="shown">How the file is named in the descriptor, with <c>/</c> separators.</param>
  /// <returns>The descriptor.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  /// <exception cref="FamilyDescriptorException">The text is not a descriptor.</exception>
  public static FamilyDescriptor Parse(string text, string shown) {
    ArgumentNullException.ThrowIfNull(text);
    ArgumentNullException.ThrowIfNull(shown);
    var yaml = new YamlStream();
    try {
      yaml.Load(new StringReader(text));
    } catch (YamlException exception) {
      throw new FamilyDescriptorException("", $"not YAML: {exception.Message}");
    }

    if (yaml.Documents.Count != 1)
      throw new FamilyDescriptorException("", "expected one YAML document");
    var root = Mapping(yaml.Documents[0].RootNode, "", _rootKeys, []);
    if (Scalar(root, "schema", "") != "1")
      throw new FamilyDescriptorException("/schema", "expected 1");

    var family = Matching(root, "family", "", FamilyPattern(), "[a-z][a-z0-9-]*");
    var repository = Matching(root, "repository", "", RepositoryPattern(), "owner/name");
    var issue = Text(root, "issue", "");
    var take = Take(root);
    var entries = Sequence(root, "entries", "").Select((node, index) => Entry(node, $"/entries/{index}")).ToImmutableArray();
    var duplicate = entries.GroupBy(entry => entry.Id).FirstOrDefault(group => group.Count() > 1);
    if (duplicate is not null)
      throw new FamilyDescriptorException("/entries", $"the ID '{duplicate.Key}' is listed more than once");
    return new(shown, family, repository, issue, take, entries);
  }

  [GeneratedRegex("^[a-z][a-z0-9-]*$")]
  private static partial Regex FamilyPattern();

  [GeneratedRegex("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
  private static partial Regex RepositoryPattern();

  [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
  private static partial Regex ExportPattern();

  [GeneratedRegex("^[^/\\\\][^\\\\]*$")]
  private static partial Regex PathPattern();

  [GeneratedRegex("^([0-9A-Fa-f]{2})*$")]
  private static partial Regex HexPattern();

  private static TakeParts Take(YamlMappingNode root) {
    var take = TakeParts.None;
    var items = Sequence(root, "take", "");
    for (var index = 0; index < items.Count; ++index) {
      var part = Value(items[index], $"/take/{index}") switch {
        "identity" => TakeParts.Identity,
        "vectors" => TakeParts.Vectors,
        "source" => TakeParts.Source,
        var other => throw new FamilyDescriptorException($"/take/{index}", $"'{other}' is not one of identity, vectors, source")
      };
      if ((take & part) != 0)
        throw new FamilyDescriptorException($"/take/{index}", $"'{Value(items[index], $"/take/{index}")}' is listed twice");
      take |= part;
    }

    return (take & TakeParts.Identity) != 0 ? take : throw new FamilyDescriptorException("/take", "'identity' is mandatory");
  }

  private static FamilyEntry Entry(YamlNode node, string at) {
    var entry = Mapping(node, at, _entryKeys, ["id", "title", "summary", "path", "language", "exports", "determinism", "exactness", "vectors"]);
    var rawId = Text(entry, "id", at);
    if (!AlgorithmId.TryParse(rawId, out var id))
      throw new FamilyDescriptorException($"{at}/id", $"'{rawId}' is no algorithm ID: 2 to 8 segments of [a-z][a-z0-9-]* joined by '.'");

    var summary = Text(entry, "summary", at);
    if (summary.Length > 200)
      throw new FamilyDescriptorException($"{at}/summary", "longer than 200 characters");

    var exports = Sequence(entry, "exports", at).Select((item, index) => {
      var export = Mapping(item, $"{at}/exports/{index}", ["name", "signature"], ["name", "signature"]);
      return new Export(Matching(export, "name", $"{at}/exports/{index}", ExportPattern(), "[A-Za-z_][A-Za-z0-9_]*"), Text(export, "signature", $"{at}/exports/{index}"));
    }).ToImmutableArray();
    if (exports.IsEmpty)
      throw new FamilyDescriptorException($"{at}/exports", "at least one export is needed");

    var names = exports.Select(export => export.Name).ToHashSet(StringComparer.Ordinal);
    return new(
      id,
      Text(entry, "title", at),
      Words(entry, "aliases", at),
      Words(entry, "tags", at),
      summary,
      Matching(entry, "path", at, PathPattern(), "a repository-relative path with '/' separators"),
      Matching(entry, "language", at, FamilyPattern(), "[a-z][a-z0-9-]*"),
      entry.Children.ContainsKey(new YamlScalarNode("profile")) ? Text(entry, "profile", at) : null,
      exports,
      [.. Optional(entry, "variants", at).Select((item, index) => Variant(item, $"{at}/variants/{index}"))],
      Choice(entry, "determinism", at, null, "deterministic", "seeded", "nondeterministic"),
      Choice(entry, "exactness", at, null, "bit-exact", "exact", "tolerance") is "tolerance" ? "tolerance" : "exact",
      [.. Optional(entry, "obligations", at).Select((item, index) => {
        var obligation = Mapping(item, $"{at}/obligations/{index}", ["kind", "text", "appliesTo"], ["kind", "text", "appliesTo"]);
        return new DocumentObligation(Matching(obligation, "kind", $"{at}/obligations/{index}", FamilyPattern(), "[a-z][a-z0-9-]*"), Text(obligation, "text", $"{at}/obligations/{index}"), Text(obligation, "appliesTo", $"{at}/obligations/{index}"));
      })],
      Choice(entry, "merge", at, "none", "none", "alternate", "source") switch { "alternate" => MergeMode.Alternate, "source" => MergeMode.Source, _ => MergeMode.None },
      Choice(entry, "status", at, "draft", "draft", "normative") == "normative" ? EntryStatus.Normative : EntryStatus.Draft,
      [.. Sequence(entry, "vectors", at).Select((item, index) => Block(item, $"{at}/vectors/{index}", names))],
      Words(entry, "requires", at));
  }

  private static Variant Variant(YamlNode node, string at) {
    var variant = Mapping(node, at, ["name", "parameters"], ["name", "parameters"]);
    var parameters = Mapping(variant.Children[new YamlScalarNode("parameters")], $"{at}/parameters", null, []);
    return new(Matching(variant, "name", at, FamilyPattern(), "[a-z][a-z0-9-]*"),
      parameters.Children.ToImmutableSortedDictionary(pair => Value(pair.Key, $"{at}/parameters"), pair => Value(pair.Value, $"{at}/parameters/{Value(pair.Key, $"{at}/parameters")}"), StringComparer.Ordinal));
  }

  private static VectorBlock Block(YamlNode node, string at, HashSet<string> exports) {
    var block = Mapping(node, at, _blockKeys, ["extractor", "export"]);
    var extractor = Choice(block, "extractor", at, null, [.. _extractorKeys.Keys.Order(StringComparer.Ordinal)]);
    var (required, allowed) = _extractorKeys[extractor];
    foreach (var key in _blockKeys.Skip(4))
      if (block.Children.ContainsKey(new YamlScalarNode(key)) && !allowed.Contains(key))
        throw new FamilyDescriptorException($"{at}/{key}", $"extractor '{extractor}' takes no '{key}'");
    foreach (var key in required)
      if (!block.Children.ContainsKey(new YamlScalarNode(key)))
        throw new FamilyDescriptorException(at, $"extractor '{extractor}' needs '{key}'");

    var export = Text(block, "export", at);
    if (!exports.Contains(export))
      throw new FamilyDescriptorException($"{at}/export", $"'{export}' is not an export of the entry");

    var result = new VectorBlock(extractor, export,
      block.Children.ContainsKey(new YamlScalarNode("protocol")) ? Matching(block, "protocol", at, FamilyPattern(), "[a-z][a-z0-9-]*") : ProtocolRegistry.Direct,
      Choice(block, "onMismatch", at, "fail", "fail", "demote") == "demote" ? MismatchPolicy.Demote : MismatchPolicy.Fail);
    return extractor switch {
      CipherNodeExtractor.ExtractorName => result with { Algorithm = Text(block, "algorithm", at) },
      ReferenceRunExtractor.ExtractorName => result with {
        Toolchain = Matching(block, "toolchain", at, FamilyPattern(), "a toolchain key"),
        Command = Command(block, at),
        Inputs = [.. Sequence(block, "inputs", at).Select((item, index) => Hex(Value(item, $"{at}/inputs/{index}"), $"{at}/inputs/{index}"))],
        Implementation = Choice(block, "implementation", at, null, "upstream", "independent") == "upstream" ? VectorOrigin.Upstream : VectorOrigin.Independent
      },
      _ => result with {
        Reference = Text(block, "reference", at),
        Values = Values(block, at)
      }
    };
  }

  private static ImmutableArray<string> Command(YamlMappingNode block, string at) {
    var command = Sequence(block, "command", at).Select((item, index) => Value(item, $"{at}/command/{index}")).ToImmutableArray();
    if (command.IsEmpty)
      throw new FamilyDescriptorException($"{at}/command", "at least one argument is needed");
    return command.Any(argument => argument.Contains(ReferenceRunExtractor.InputPlaceholder, StringComparison.Ordinal))
      ? command
      : throw new FamilyDescriptorException($"{at}/command", $"no argument holds {ReferenceRunExtractor.InputPlaceholder}");
  }

  private static ImmutableArray<PublishedValue> Values(YamlMappingNode block, string at) {
    var values = Sequence(block, "values", at).Select((item, index) => {
      var value = Mapping(item, $"{at}/values/{index}", ["input", "output"], ["input", "output"]);
      return new PublishedValue(Hex(Text(value, "input", $"{at}/values/{index}", allowEmpty: true), $"{at}/values/{index}/input"), Hex(Text(value, "output", $"{at}/values/{index}", allowEmpty: true), $"{at}/values/{index}/output"));
    }).ToImmutableArray();
    return values.IsEmpty ? throw new FamilyDescriptorException($"{at}/values", "at least one value is needed") : values;
  }

  private static ImmutableArray<byte> Hex(string text, string at)
    => HexPattern().IsMatch(text) ? [.. Convert.FromHexString(text)] : throw new FamilyDescriptorException(at, $"'{text}' is not hex bytes");

  private static YamlMappingNode Mapping(YamlNode node, string at, string[]? keys, string[] required) {
    if (node is not YamlMappingNode mapping)
      throw new FamilyDescriptorException(at, "expected a mapping");
    foreach (var key in mapping.Children.Keys) {
      var name = Value(key, at);
      if (keys is not null && !keys.Contains(name))
        throw new FamilyDescriptorException($"{at}/{name}", "unknown key");
    }

    foreach (var key in required)
      if (!mapping.Children.ContainsKey(new YamlScalarNode(key)))
        throw new FamilyDescriptorException(at, $"missing key '{key}'");
    return mapping;
  }

  private static string Value(YamlNode node, string at)
    => node is YamlScalarNode { Value: { } value } ? value : throw new FamilyDescriptorException(at, "expected a scalar");

  private static string Scalar(YamlMappingNode mapping, string key, string at)
    => mapping.Children.TryGetValue(new YamlScalarNode(key), out var node) ? Value(node, $"{at}/{key}") : throw new FamilyDescriptorException(at, $"missing key '{key}'");

  private static string Text(YamlMappingNode mapping, string key, string at, bool allowEmpty = false) {
    var text = Scalar(mapping, key, at);
    return text.Length > 0 || allowEmpty ? text : throw new FamilyDescriptorException($"{at}/{key}", "must not be empty");
  }

  private static string Matching(YamlMappingNode mapping, string key, string at, Regex pattern, string described) {
    var text = Scalar(mapping, key, at);
    return pattern.IsMatch(text) ? text : throw new FamilyDescriptorException($"{at}/{key}", $"'{text}' is not {described}");
  }

  private static string Choice(YamlMappingNode mapping, string key, string at, string? fallback, params string[] choices) {
    if (fallback is not null && !mapping.Children.ContainsKey(new YamlScalarNode(key)))
      return fallback;
    var text = Scalar(mapping, key, at);
    return choices.Contains(text) ? text : throw new FamilyDescriptorException($"{at}/{key}", $"'{text}' is not one of {string.Join(", ", choices)}");
  }

  private static IReadOnlyList<YamlNode> Sequence(YamlMappingNode mapping, string key, string at) {
    if (!mapping.Children.TryGetValue(new YamlScalarNode(key), out var node))
      throw new FamilyDescriptorException(at, $"missing key '{key}'");
    return node is YamlSequenceNode sequence ? [.. sequence.Children] : throw new FamilyDescriptorException($"{at}/{key}", "expected a list");
  }

  private static IReadOnlyList<YamlNode> Optional(YamlMappingNode mapping, string key, string at)
    => mapping.Children.ContainsKey(new YamlScalarNode(key)) ? Sequence(mapping, key, at) : [];

  private static ImmutableArray<string> Words(YamlMappingNode mapping, string key, string at) {
    var words = Optional(mapping, key, at).Select((item, index) => Value(item, $"{at}/{key}/{index}")).ToImmutableArray();
    if (words.Any(word => word.Length is 0 or > 64))
      throw new FamilyDescriptorException($"{at}/{key}", "every key has 1 to 64 characters");
    return words.Distinct(StringComparer.Ordinal).Count() == words.Length ? words : throw new FamilyDescriptorException($"{at}/{key}", "a key is listed twice");
  }

}
