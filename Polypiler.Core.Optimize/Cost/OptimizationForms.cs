using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.Optimize.Cost;

/// <summary>One optional form of <c>spec/optimize/forms.yaml</c>.</summary>
/// <param name="Name">The name a cost profile lists, such as <c>data.overlap</c>.</param>
/// <param name="Meaning">When a profile lists it.</param>
/// <param name="ConsumedBy">The issues of the optimizations that ask for it, such as <c>#1207, #1199</c>.</param>
public sealed record FormInfo(string Name, string Meaning, string ConsumedBy);

/// <summary>
/// The registry of the optional forms a cost profile may list under <c>forms</c> (#1205), read from
/// <c>spec/optimize/forms.yaml</c>, which the assembly embeds; schema
/// <c>spec/schemas/optimization-forms.schema.json</c>. A form says that the target's backend realizes
/// something whose benefit depends on the target; a pass asks <see cref="ICostModel.IsAvailable"/>, never
/// the profile's list.
/// </summary>
public static class OptimizationForms {

  /// <summary>The name of the embedded registry.</summary>
  public const string ResourceName = "Polypiler.Core.Optimize.Cost.forms.yaml";

  private static readonly Lazy<IReadOnlyList<FormInfo>> _registered = new(Load);

  /// <summary>The registered forms in the order of the file.</summary>
  public static IReadOnlyList<FormInfo> Registered => _registered.Value;

  private static readonly Lazy<IReadOnlyDictionary<string, FormInfo>> _all = new(() => Registered.ToDictionary(form => form.Name, StringComparer.Ordinal));

  /// <summary>The registered forms by name; names are case-sensitive. <see cref="Registered"/> keeps the order of the file.</summary>
  public static IReadOnlyDictionary<string, FormInfo> All => _all.Value;

  /// <summary>Reads a registry from its text.</summary>
  /// <param name="yaml">The text of a <c>forms.yaml</c>.</param>
  /// <returns>The forms in the order of the text.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="yaml"/> is <see langword="null"/>.</exception>
  /// <exception cref="FormatException">The text is not a registry: not YAML, a key missing or unknown, a name malformed or registered twice, a form without a consumer.</exception>
  public static IReadOnlyList<FormInfo> Parse(string yaml) {
    ArgumentNullException.ThrowIfNull(yaml);
    var stream = new YamlStream();
    try {
      stream.Load(new StringReader(yaml));
    } catch (YamlException exception) {
      throw Invalid(exception.Message);
    }

    if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root)
      throw Invalid("one mapping with the keys schema and forms is required");
    if (root.Children.Count != 2 || !root.Children.TryGetValue(new YamlScalarNode("schema"), out var schema) || !root.Children.TryGetValue(new YamlScalarNode("forms"), out var forms))
      throw Invalid("one mapping with the keys schema and forms is required");
    if (schema is not YamlScalarNode { Style: ScalarStyle.Plain, Value: "1" })
      throw Invalid("schema: 1 is required");
    if (forms is not YamlSequenceNode { Children.Count: > 0 } list)
      throw Invalid("forms: a non-empty list is required");

    var result = new List<FormInfo>();
    foreach (var item in list.Children) {
      var at = $"forms[{result.Count}]";
      if (item is not YamlMappingNode entry || entry.Children.Count != 3)
        throw Invalid($"{at}: name, meaning and consumedBy are required, and nothing else");

      var name = Text(entry, "name", at);
      if (!IsName(name))
        throw Invalid($"{at}.name: '{name}' is not a dotted lower-case name");
      if (result.Exists(form => form.Name == name))
        throw Invalid($"{at}.name: '{name}' is registered twice");

      var meaning = Text(entry, "meaning", at);
      if (!entry.Children.TryGetValue(new YamlScalarNode("consumedBy"), out var consumers) || consumers is not YamlSequenceNode { Children.Count: > 0 } issues
        || issues.Children.Any(issue => issue is not YamlScalarNode { Value: { } number } || !IsIssue(number)))
        throw Invalid($"{at}.consumedBy: a non-empty list of issues '#<number>' is required");

      result.Add(new(name, meaning, string.Join(", ", issues.Children.Cast<YamlScalarNode>().Select(issue => issue.Value))));
    }
    return result;
  }

  private static string Text(YamlMappingNode entry, string key, string at)
    => entry.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlScalarNode { Value: { Length: > 0 } text }
      ? text
      : throw Invalid($"{at}.{key}: a non-empty text is required");

  /// <summary>Whether a name is two or more dot-separated parts of lower-case letters, digits and inner hyphens, each starting with a letter.</summary>
  private static bool IsName(string name)
    => name.Split('.') is { Length: >= 2 } parts && parts.All(part => part.Length > 0 && char.IsAsciiLetterLower(part[0]) && part[^1] != '-'
      && !part.Contains("--", StringComparison.Ordinal) && part.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'));

  private static bool IsIssue(string text) => text.Length > 1 && text[0] == '#' && text[1] != '0' && text.Skip(1).All(char.IsAsciiDigit);

  private static FormatException Invalid(string problem) => new($"forms.yaml: {problem}");

  private static IReadOnlyList<FormInfo> Load() {
    using var stream = typeof(OptimizationForms).Assembly.GetManifestResourceStream(ResourceName)!;
    using var reader = new StreamReader(stream);
    return Parse(reader.ReadToEnd());
  }

}
