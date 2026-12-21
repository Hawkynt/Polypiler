using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Polypiler.Core.Backends.Perl;

namespace Polypiler.Tooling.Cipher;

/// <summary>
/// The known-answer tests of a translation to Perl: a driver, <c>kat.pl</c>, beside the translated
/// modules in <c>src/lib</c>, and the vectors it runs, <c>kats.json</c>. Perl reflects through its
/// symbol tables, so the driver finds the algorithm in a list a package variable of the translation
/// holds, sets properties through their setters or hash keys and calls methods by the names the backend
/// gives them. Perl's scalars carry no declared type: a number is given as a number, a byte array as a
/// reference to an array of numbers. It writes one JSON line per vector to <c>results.jsonl</c> as soon
/// as the vector is done, so that the vectors before a hang still count.
/// </summary>
public static class KatPerl {

  /// <summary>The folder below the target's folder the translation is written to; its modules are in <c>lib</c> below it.</summary>
  public const string Sources = "src";

  /// <summary>The driver.</summary>
  public const string Driver = "kat.pl";

  /// <summary>The outcomes the driver writes, one JSON object per line.</summary>
  public const string Results = "results.jsonl";

  /// <summary>The perl the driver runs on, as the pinned toolchain installs it (<c>tooling/toolchains.lock</c>).</summary>
  public const string Executable = "perl";

  private static readonly JsonSerializerOptions _json = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  /// <summary>
  /// The Perl name of a method of a translated class, as the backend names it: the JavaScript name in
  /// snake_case without the underscores around it, a reserved word with an underscore behind it, and
  /// one leading underscore where the name has one, which the backend gives a private method.
  /// </summary>
  /// <param name="name">The JavaScript name, <c>setKey</c>.</param>
  /// <returns>The Perl name, <c>set_key</c>.</returns>
  public static string Method(string name) {
    ArgumentNullException.ThrowIfNull(name);
    var snake = PerlNaming.Snake(name).Trim('_');
    var bare = snake.Length == 0 ? "member" : PerlNaming.Usable(snake);
    return name.StartsWith('_') ? "_" + bare : bare;
  }

  /// <summary>The hash key of a field of a translated object: the JavaScript name in snake_case without the underscores around it.</summary>
  /// <param name="name">The JavaScript name, <c>keySize</c>.</param>
  /// <returns>The key, <c>key_size</c>.</returns>
  public static string Key(string name) {
    ArgumentNullException.ThrowIfNull(name);
    var key = PerlNaming.Snake(name).Trim('_');
    return key.Length == 0 ? name : key;
  }

  /// <summary>Writes the driver and the vectors into a folder.</summary>
  /// <param name="folder">The target's folder, which holds the translation in <see cref="Sources"/>.</param>
  /// <param name="checkable">The vectors a translation can be checked on.</param>
  /// <returns>The name of every vector, in the order of <c>kats.json</c>.</returns>
  public static IReadOnlyList<string> Write(string folder, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, Driver), KatHarness.Template("kat.pl.txt"));
    var ids = new List<string>();
    var vectors = new JsonArray();
    foreach (var (algorithm, vector) in checkable) {
      var id = $"{algorithm.Name} #{algorithm.Vectors.ToList().IndexOf(vector) + 1}";
      ids.Add(id);
      vectors.Add(new JsonObject {
        ["id"] = id,
        ["algorithm"] = algorithm.Name,
        ["inverse"] = JsonNode.Parse("{\"t\":\"bool\",\"v\":" + (vector.Inverse ? "true" : "false") + "}"),
        ["steps"] = new JsonArray([.. vector.Steps.Select(step => (JsonNode)new JsonObject {
          ["call"] = step.IsCall,
          ["method"] = Method(step.Name),
          ["setter"] = Method("set_" + step.Name),
          ["key"] = Key(step.Name),
          ["values"] = new JsonArray([.. step.Values.Select(value => Named(JsonNode.Parse(value.Json.GetRawText())))])
        })]),
        ["input"] = JsonNode.Parse(vector.Input.Json.GetRawText()),
        ["answer"] = Convert.ToHexStringLower(vector.Answer!.Bytes!)
      });
    }

    File.WriteAllText(Path.Combine(folder, "kats.json"), vectors.ToJsonString(_json) + "\n");
    return ids;
  }

  /// <summary>
  /// A recorded value with the Perl names of what configures an instance in it (#2469): every step of an
  /// <c>instance</c>, <c>{"call": name, "args": [..]}</c> or <c>{"set": name, "value": v}</c>, as the steps of a
  /// vector are - whether it calls, the method, the setter, the key and the values - wherever it stands in the value.
  /// </summary>
  /// <param name="value">The value as the recording holds it.</param>
  /// <returns>The value the driver takes.</returns>
  public static JsonNode? Named(JsonNode? value) {
    if (value is not JsonObject recorded)
      return value;
    if (recorded["t"]?.GetValue<string>() == "instance" && recorded["steps"] is JsonArray steps) {
      recorded["steps"] = new JsonArray([.. steps.Select(step => (JsonNode)(step!["call"] is JsonNode called
        ? Step(true, called.GetValue<string>(), [.. step["args"]!.AsArray().Select(argument => Named(argument?.DeepClone()))])
        : Step(false, step["set"]!.GetValue<string>(), [Named(step["value"]?.DeepClone())])))]);
    } else if (recorded["v"] is JsonArray items) {
      recorded["v"] = new JsonArray([.. items.Select(item => Named(item?.DeepClone()))]);
    }

    return recorded;
  }

  private static JsonObject Step(bool call, string name, IReadOnlyList<JsonNode?> values) => new() {
    ["call"] = call,
    ["method"] = Method(name),
    ["setter"] = Method("set_" + name),
    ["key"] = Key(name),
    ["values"] = new JsonArray([.. values])
  };

  /// <summary>The outcomes of <see cref="Results"/> by the position of the vector; a line that is no outcome is left out.</summary>
  /// <param name="text">The text of the file.</param>
  public static IReadOnlyDictionary<int, (bool Passed, string Message)> ReadResults(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var outcomes = new Dictionary<int, (bool, string)>();
    foreach (var line in text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)) {
      try {
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var position)
          && root.TryGetProperty("passed", out var passed) && passed.ValueKind is JsonValueKind.True or JsonValueKind.False)
          outcomes[position] = (passed.GetBoolean(), root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String ? message.GetString()! : "");
      } catch (JsonException) {
        // A line cut off by a timeout is no outcome.
      }
    }

    return outcomes;
  }

  /// <summary>
  /// Why the driver gave no outcome: the first line perl wrote - the error that stopped the translation
  /// from loading, as the driver keeps warnings quiet - without the folders of a file it names; the
  /// lines with which perl only reports that a require or a BEGIN block failed come after it.
  /// </summary>
  /// <param name="text">What perl wrote on standard error and standard output.</param>
  public static string FirstError(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var lines = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
    var line = lines.FirstOrDefault(line => !line.StartsWith("Compilation failed in require", StringComparison.Ordinal) && !line.StartsWith("BEGIN failed", StringComparison.Ordinal)) ?? lines.FirstOrDefault();
    if (line is null)
      return "no output";

    // perl names the file with its folders: they differ from run to run and say nothing about the error.
    var at = line.LastIndexOf(" at ", StringComparison.Ordinal);
    var place = line.IndexOf(" line ", at < 0 ? 0 : at, StringComparison.Ordinal);
    return at >= 0 && place > at ? $"{line[..at]} at {Path.GetFileName(line[(at + 4)..place])}{line[place..]}" : line;
  }

}
