using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Polypiler.Core.Types.Features;

/// <summary>
/// The shared semantic feature registry (OBJ-REGISTRY, #150): the features of PRD §30.1, read from
/// <c>spec/objects/features.yaml</c>. The registry is data: loading it changes no IR, and a name is
/// never aliased: two spellings of one feature are an error of the file, not a convenience.
/// </summary>
public sealed partial class FeatureRegistry {

  /// <summary>The version of the file's form this reader understands.</summary>
  public const int Schema = 1;

  /// <summary>The longest edit distance at which <see cref="Suggest"/> still names a feature.</summary>
  public const int SuggestionDistance = 2;

  /// <summary>The keys of the twenty rows of PRD §30.1, in the order of the table.</summary>
  public static ImmutableArray<string> Rows { get; } = [
    "generics", "overloads", "parameters", "variadics", "classes", "multiple-inheritance", "structural-types",
    "unions-enums", "pattern-switch", "closures", "traits-mixins", "properties-events", "statics", "reflection",
    "exceptions", "error-resume", "coroutines", "concurrency", "tail-calls", "annotations"
  ];

  private static readonly IDeserializer _reader = new DeserializerBuilder()
    .WithNamingConvention(CamelCaseNamingConvention.Instance)
    .Build();

  private readonly Dictionary<string, FeatureDescriptor> _byName;

  private FeatureRegistry(IReadOnlyList<FeatureDescriptor> features) {
    this.All = [.. features.OrderBy(feature => feature.Name, StringComparer.Ordinal)];
    this._byName = features.ToDictionary(feature => feature.Name, StringComparer.Ordinal);
  }

  /// <summary>Every feature, in ordinal order of the names.</summary>
  public IReadOnlyList<FeatureDescriptor> All { get; }

  [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
  private static partial Regex KebabCase();

  /// <summary>Whether a text is a name a feature may have: lower-case words of letters and digits joined by single hyphens, starting with a letter.</summary>
  /// <param name="name">The text.</param>
  /// <returns><see langword="true"/> for a name.</returns>
  public static bool IsName(string? name) => name is not null && KebabCase().IsMatch(name);

  /// <summary>Reads a registry file; every rule it breaks is reported as one <c>PLY0700</c>.</summary>
  /// <param name="path">The file.</param>
  /// <param name="sink">Receives the problems.</param>
  /// <returns>The registry, or <see langword="null"/> when the file broke any rule.</returns>
  public static FeatureRegistry? Load(string path, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(path);
    ArgumentNullException.ThrowIfNull(sink);
    try {
      return Read(File.ReadAllText(path), path, sink);
    } catch (IOException exception) {
      return Unreadable(path, exception, sink);
    } catch (UnauthorizedAccessException exception) {
      return Unreadable(path, exception, sink);
    }
  }

  private static FeatureRegistry? Unreadable(string path, Exception exception, IDiagnosticSink sink) {
    sink.Report(Diagnostic.Create(FeatureDiagnostics.Invalid, null, path, exception.Message));
    return null;
  }

  /// <summary>Reads the text of a registry file; every rule it breaks is reported as one <c>PLY0700</c>.</summary>
  /// <param name="text">The YAML.</param>
  /// <param name="name">The name of the file, which the diagnostics quote.</param>
  /// <param name="sink">Receives the problems.</param>
  /// <returns>The registry, or <see langword="null"/> when the text broke any rule.</returns>
  public static FeatureRegistry? Read(string text, string name, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(text);
    ArgumentNullException.ThrowIfNull(name);
    ArgumentNullException.ThrowIfNull(sink);
    var problems = new List<string>();
    var features = new List<FeatureDescriptor>();
    FeatureFile? file;
    try {
      file = _reader.Deserialize<FeatureFile?>(text);
    } catch (YamlException exception) {
      file = null;
      problems.Add(exception.Message);
    }

    if (problems.Count == 0)
      Check(file, problems, features);

    foreach (var problem in problems)
      sink.Report(Diagnostic.Create(FeatureDiagnostics.Invalid, null, name, problem));

    return problems.Count == 0 ? new(features) : null;
  }

  private static void Check(FeatureFile? file, List<string> problems, List<FeatureDescriptor> features) {
    if (file is null) {
      problems.Add("the file is empty");
      return;
    }

    if (file.Schema != Schema)
      problems.Add($"schema {file.Schema} is not {Schema}");
    if (file.Features is null) {
      problems.Add("'features' is missing");
      return;
    }

    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (var entry in file.Features) {
      if (!IsName(entry.Name)) {
        problems.Add($"name '{entry.Name}' is not in kebab case");
        continue;
      }

      var name = entry.Name!;
      var before = problems.Count;
      if (!seen.Add(name))
        problems.Add($"duplicate name '{name}'");
      if (!Rows.Contains(entry.Row ?? ""))
        problems.Add($"'{name}' has the row '{entry.Row}', which is not a row of PRD §30.1");
      if (entry.Planned && string.IsNullOrEmpty(entry.Lowering))
        problems.Add($"'{name}' is planned without a lowering issue");
      if (entry.Planned && (entry.Fallbacks is null || entry.Fallbacks.Count == 0))
        problems.Add($"'{name}' is planned without fallbacks");
      if (problems.Count == before)
        features.Add(new(name, entry.Row!, [.. entry.Semantics ?? []], [.. entry.Fallbacks ?? []], entry.Planned, entry.Lowering));
    }
  }

  /// <summary>Looks a feature up by its exact name.</summary>
  /// <param name="name">The name.</param>
  /// <param name="descriptor">The feature, or <see langword="null"/>.</param>
  /// <returns>Whether the name is a feature of the registry.</returns>
  public bool TryGet(string name, out FeatureDescriptor descriptor) {
    ArgumentNullException.ThrowIfNull(name);
    return this._byName.TryGetValue(name, out descriptor!);
  }

  /// <summary>
  /// The feature whose name is nearest a text no feature has: the one at the smallest edit distance
  /// (Levenshtein) of at most <see cref="SuggestionDistance"/>, the first in ordinal order among those
  /// equally near.
  /// </summary>
  /// <param name="unknown">The text.</param>
  /// <returns>The name, or <see langword="null"/> when none is near enough.</returns>
  public string? Suggest(string unknown) {
    ArgumentNullException.ThrowIfNull(unknown);
    return this.All
      .Select(feature => (feature.Name, Distance: Distance(unknown, feature.Name)))
      .Where(candidate => candidate.Distance <= SuggestionDistance)
      .OrderBy(candidate => candidate.Distance)
      .ThenBy(candidate => candidate.Name, StringComparer.Ordinal)
      .Select(candidate => candidate.Name)
      .FirstOrDefault();
  }

  /// <summary>The number of single-character insertions, deletions and substitutions that turn one text into another.</summary>
  /// <param name="first">The one text.</param>
  /// <param name="second">The other.</param>
  /// <returns>The distance.</returns>
  public static int Distance(string first, string second) {
    ArgumentNullException.ThrowIfNull(first);
    ArgumentNullException.ThrowIfNull(second);
    var previous = new int[second.Length + 1];
    var current = new int[second.Length + 1];
    for (var column = 0; column <= second.Length; ++column)
      previous[column] = column;
    for (var row = 1; row <= first.Length; ++row) {
      current[0] = row;
      for (var column = 1; column <= second.Length; ++column) {
        var substitution = previous[column - 1] + (first[row - 1] == second[column - 1] ? 0 : 1);
        current[column] = Math.Min(substitution, Math.Min(previous[column], current[column - 1]) + 1);
      }

      (previous, current) = (current, previous);
    }

    return previous[second.Length];
  }

  private sealed class FeatureFile {
    public int Schema { get; set; }
    public List<FeatureEntry>? Features { get; set; }
  }

  private sealed class FeatureEntry {
    public string? Name { get; set; }
    public string? Row { get; set; }
    public List<string>? Semantics { get; set; }
    public List<string>? Fallbacks { get; set; }
    public bool Planned { get; set; }
    public string? Lowering { get; set; }
  }

}
