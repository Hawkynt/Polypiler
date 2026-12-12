using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Catalog.Naming;

/// <summary>
/// The reserved words of the languages <see cref="TargetNameMapper"/> renders for (#601): the document
/// <c>spec/catalog/reserved-words.yaml</c>, embedded in this assembly. Per language a list of words and whether they
/// are matched with case.
/// </summary>
public sealed class ReservedWords {

  /// <summary>The path of the document, relative to the repository root.</summary>
  public const string DocumentPath = "spec/catalog/reserved-words.yaml";

  private const string _resource = "Polypiler.Catalog.Naming.reserved-words.yaml";

  private static readonly Lazy<ReservedWords> _embedded = new(() => {
    using var stream = typeof(ReservedWords).Assembly.GetManifestResourceStream(_resource)!;
    using var reader = new StreamReader(stream);
    return Parse(reader.ReadToEnd());
  });

  private readonly FrozenDictionary<string, (bool CaseSensitive, FrozenSet<string> Words)> _byLanguage;

  private ReservedWords(FrozenDictionary<string, (bool CaseSensitive, FrozenSet<string> Words)> byLanguage) => this._byLanguage = byLanguage;

  /// <summary>The reserved words the assembly embeds.</summary>
  public static ReservedWords Embedded => _embedded.Value;

  /// <summary>The languages the document lists, ordinally sorted.</summary>
  public IReadOnlyList<string> Languages => [.. this._byLanguage.Keys.Order(StringComparer.Ordinal)];

  /// <summary>Whether a word is reserved in a language; a language the document does not list reserves nothing.</summary>
  /// <param name="language">The language.</param>
  /// <param name="word">The word, as it is rendered.</param>
  /// <returns>Whether the word needs the suffix <c>_</c>.</returns>
  public bool IsReserved(string language, string word)
    => this._byLanguage.TryGetValue(language, out var entry) && entry.Words.Contains(entry.CaseSensitive ? word : word.ToLowerInvariant());

  /// <summary>Reads the document.</summary>
  /// <param name="text">Its text.</param>
  /// <returns>The words.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
  /// <exception cref="FormatException">The text is not YAML of the document's shape.</exception>
  public static ReservedWords Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var yaml = new YamlStream();
    try {
      yaml.Load(new StringReader(text));
    } catch (YamlException exception) {
      throw new FormatException($"reserved words: not YAML: {exception.Message}", exception);
    }

    if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root
      || !root.Children.TryGetValue(new YamlScalarNode("languages"), out var node) || node is not YamlMappingNode languages)
      throw new FormatException("reserved words: expected a mapping with a 'languages' mapping");

    var byLanguage = new Dictionary<string, (bool, FrozenSet<string>)>(StringComparer.Ordinal);
    foreach (var (key, value) in languages.Children) {
      var language = ((YamlScalarNode)key).Value!;
      if (value is not YamlMappingNode entry
        || !entry.Children.TryGetValue(new YamlScalarNode("caseSensitive"), out var flag) || flag is not YamlScalarNode { Value: "true" or "false" } sensitive
        || !entry.Children.TryGetValue(new YamlScalarNode("words"), out var list) || list is not YamlSequenceNode words
        || words.Children.Any(word => word is not YamlScalarNode { Value.Length: > 0 }))
        throw new FormatException($"reserved words: language '{language}' needs 'caseSensitive' true or false and a 'words' list of words");

      var caseSensitive = sensitive.Value == "true";
      byLanguage[language] = (caseSensitive, words.Children.Select(word => ((YamlScalarNode)word).Value!).Select(word => caseSensitive ? word : word.ToLowerInvariant()).ToFrozenSet(StringComparer.Ordinal));
    }

    return new(byLanguage.ToFrozenDictionary(StringComparer.Ordinal));
  }

}
