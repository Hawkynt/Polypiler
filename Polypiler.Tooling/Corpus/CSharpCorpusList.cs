using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tooling.Corpus;

/// <summary>A published value of a method, which the original has to reproduce before anything is compared with it.</summary>
/// <param name="Arguments">The arguments: hexadecimal bytes for a span, a number otherwise.</param>
/// <param name="Expected">The result: a decimal number or a hexadecimal one after <c>0x</c>, hexadecimal bytes of a method that returns <c>byte[]</c>, or <see cref="Throws"/>.</param>
/// <param name="Source">Who published the value.</param>
public sealed record CSharpCorpusVector(IReadOnlyList<string> Arguments, string Expected, string Source) {

  /// <summary>What a vector expects whose input the method has to reject.</summary>
  public const string Throws = "throws";

}

/// <summary>A method an entry checks.</summary>
/// <param name="Name">Its name, which one method of the class has.</param>
/// <param name="Vectors">Its published values, possibly none.</param>
/// <param name="Throws">Whether the original rejects some inputs, by any exception; a translation then has to reject the same ones.</param>
/// <param name="Decodes">The encoder whose streams are the inputs, <c>LzfxCompressor.Compress</c>: a method of a class in the fixture's files.</param>
/// <param name="Values">The arguments of parameters that do not take any value, by the parameter: the sizes of a hash, an escape byte (#3858). Written as those of a vector.</param>
public sealed record CSharpCorpusMethod(
  string Name, IReadOnlyList<CSharpCorpusVector> Vectors, bool Throws = false, string? Decodes = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? Values = null);

/// <summary>One class of a pinned C# file (#2886).</summary>
/// <param name="Id">The name of the entry, <c>checksum.adler</c>.</param>
/// <param name="Fixture">The fixture of <c>corpus.yaml</c> whose file declares the class.</param>
/// <param name="Type">The class.</param>
/// <param name="Methods">The methods to check, at least one.</param>
/// <param name="Uses">The other types of the fixture's files the class needs, which are translated with it (#3858).</param>
/// <param name="Adapter">The members of a class of the entry's own, named <paramref name="Type"/>, which calls the fixture's files where a driver cannot: overloads, objects, streams, tuples (#4042).</param>
/// <param name="States">For a whole folder (#4572), what each target made of it when the report was written, by the name of the target: <see cref="Passes"/>, <see cref="Refused"/> or <see cref="Differs"/>.</param>
public sealed record CSharpCorpusEntry(string Id, string Fixture, string Type, IReadOnlyList<CSharpCorpusMethod> Methods, IReadOnlyList<string>? Uses = null, string? Adapter = null, IReadOnlyDictionary<string, string>? States = null) {

  /// <summary>Every input gives the result of the original.</summary>
  public const string Passes = "passes";

  /// <summary>Polypiler wrote no translation and said why.</summary>
  public const string Refused = "refused";

  /// <summary>The translation does not build, or gives another result for some input.</summary>
  public const string Differs = "differs";

  /// <summary>
  /// Whether the entry is a whole folder (#4572): every file of its fixture is given to <c>translate</c> as it
  /// is, in one folder, where a class is cut out of its files.
  /// </summary>
  [JsonIgnore]
  public bool IsFolder => this.States is not null;

  /// <summary>The state a run found.</summary>
  /// <param name="result">What the target made of the entry.</param>
  public static string StateOf(KatTargetResult result) {
    ArgumentNullException.ThrowIfNull(result);
    return result.AllPassed ? Passes : result.Stage == KatStage.Refused ? Refused : Differs;
  }

}

/// <summary>
/// <c>tooling/corpus/csharp.yaml</c> (#2886): the classes of pinned C# repositories that are translated
/// and held against the original. A property it does not know, a missing one, a value of another kind
/// and an entry named twice are <c>PLY0026</c>.
/// </summary>
/// <param name="Schema">The version of the format, 1.</param>
/// <param name="Entries">The classes, in the order of the report.</param>
/// <param name="Folders">The whole folders (#4572), in the order of the report.</param>
public sealed record CSharpCorpusList(int Schema, IReadOnlyList<CSharpCorpusEntry> Entries, IReadOnlyList<CSharpCorpusEntry>? Folders = null) {

  /// <summary>Where the list is, relative to the repository root.</summary>
  public const string RepositoryPath = "tooling/corpus/csharp.yaml";

  private static readonly JsonSerializerOptions _strict = new() {
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true
  };

  /// <summary>Reads the list of a repository.</summary>
  /// <param name="root">The repository root.</param>
  /// <exception cref="CorpusException">The file cannot be read or is no valid list (<c>PLY0026</c>).</exception>
  public static CSharpCorpusList Load(string root) {
    try {
      return Parse(File.ReadAllText(Path.Combine(root, RepositoryPath)));
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      throw Problem($"cannot be read: {exception.Message}");
    }
  }

  /// <summary>Reads the text of a list.</summary>
  /// <param name="text">The YAML.</param>
  /// <exception cref="CorpusException">The text is no valid list (<c>PLY0026</c>).</exception>
  public static CSharpCorpusList Parse(string text) {
    CSharpCorpusList? list;
    try {
      var document = YamlToJson.Read(text, out _);
      if (HoldsNull(document))
        throw Problem("a value is missing");

      list = document.Deserialize<CSharpCorpusList>(_strict);
    } catch (Exception exception) when (exception is YamlToJsonException or JsonException) {
      throw Problem(exception.Message);
    }

    if (list!.Schema != 1)
      throw Problem($"unsupported schema {list.Schema}");
    var folders = list.Folders ?? [];
    var all = list.Entries.Concat(folders).ToList();
    if (all.GroupBy(entry => entry.Id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
      throw Problem($"entry '{twice.Key}' is declared twice");
    if (all.FirstOrDefault(entry => entry.Methods.Count == 0) is { } empty)
      throw Problem($"entry '{empty.Id}' names no method");
    if (list.Entries.FirstOrDefault(entry => entry.IsFolder) is { } mistaken)
      throw Problem($"entry '{mistaken.Id}' has states, which only a folder has");
    foreach (var folder in folders) {
      if (folder.States is not { } states || folder.Adapter is null || folder.Uses is not null)
        throw Problem($"folder '{folder.Id}' needs 'states' and an 'adapter', and no 'uses': all of its types are translated");
      if (states.FirstOrDefault(state => !CSharpCorpusCommand.Targets.Contains(state.Key) || state.Value is not (CSharpCorpusEntry.Passes or CSharpCorpusEntry.Refused or CSharpCorpusEntry.Differs)) is { Key: { } target } wrong)
        throw Problem($"folder '{folder.Id}' has the state '{wrong.Value}' of '{target}', not one of a target that is {CSharpCorpusEntry.Passes}, {CSharpCorpusEntry.Refused} or {CSharpCorpusEntry.Differs}");
    }

    return list;
  }

  /// <summary>A <c>PLY0026</c> about the list.</summary>
  internal static CorpusException Problem(string reason) => new(CorpusDiagnostics.Manifest($"{RepositoryPath}: {reason}"));

  private static bool HoldsNull(JsonNode? node) => node switch {
    null => true,
    JsonArray items => items.Any(HoldsNull),
    JsonObject properties => properties.Any(property => HoldsNull(property.Value)),
    _ => false
  };

}
