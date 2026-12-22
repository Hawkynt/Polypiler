using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Polypiler.Core.Backends.Python;

namespace Polypiler.Tooling.Cipher;

/// <summary>
/// The known-answer tests of a translation to Python (#2433): a driver, <c>kat.py</c>, beside the
/// translated modules in <c>src</c>, and the vectors it runs, <c>kats.json</c>. Python reflects, so the
/// driver finds the algorithm in the registry of the translation, sets properties and calls methods by
/// the names the backend gives them, and converts each recorded value to the type the annotation of
/// the setter or the parameter states. It writes one JSON line per vector to <c>results.jsonl</c> as soon
/// as the vector is done, so that the vectors before a hang still count.
/// </summary>
public static class KatPython {

  /// <summary>The folder below the target's folder the translation is written to, which the driver imports from.</summary>
  public const string Sources = "src";

  /// <summary>The driver.</summary>
  public const string Driver = "kat.py";

  /// <summary>The outcomes the driver writes, one JSON object per line.</summary>
  public const string Results = "results.jsonl";

  private static readonly JsonSerializerOptions _json = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  /// <summary>The CPython the driver runs on: <c>python3</c>, <c>python</c> on Windows, as the pinned toolchain installs it.</summary>
  public static string Executable => OperatingSystem.IsWindows() ? "python" : "python3";

  /// <summary>
  /// The Python name of a member of a translated class, as the backend names an attribute, property or
  /// method of JavaScript: the name in snake_case without the underscores around it, a keyword with an
  /// underscore behind it, and one leading underscore where the name has one.
  /// </summary>
  /// <param name="name">The JavaScript name, <c>setKey</c>.</param>
  /// <returns>The Python name, <c>set_key</c>.</returns>
  public static string Member(string name) {
    ArgumentNullException.ThrowIfNull(name);
    var snake = PythonNaming.Snake(name).Trim('_');
    var bare = snake.Length == 0 ? "member" : PythonNaming.Keywords.Contains(snake) || char.IsAsciiDigit(snake[0]) ? PythonNaming.Usable(snake) : snake;
    return PythonNaming.KeepsUnderscore(name) ? "_" + bare : bare;
  }

  /// <summary>Writes the driver and the vectors into a folder.</summary>
  /// <param name="folder">The target's folder, which holds the translation in <see cref="Sources"/>.</param>
  /// <param name="checkable">The vectors a translation can be checked on.</param>
  /// <returns>The name of every vector, in the order of <c>kats.json</c>.</returns>
  public static IReadOnlyList<string> Write(string folder, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, Driver), KatHarness.Template("kat.py.txt"));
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
          ["name"] = Member(step.Name),
          ["call"] = step.IsCall,
          ["values"] = new JsonArray([.. step.Values.Select(value => Named(JsonNode.Parse(value.Json.GetRawText())))])
        })]),
        ["input"] = Named(JsonNode.Parse(vector.Input.Json.GetRawText())),
        ["answer"] = Convert.ToHexStringLower(vector.Answer!.Bytes!)
      });
    }

    File.WriteAllText(Path.Combine(folder, "kats.json"), vectors.ToJsonString(_json) + "\n");
    return ids;
  }

  /// <summary>
  /// A recorded value whose instances - the block cipher of a mode, made by its own steps - set and call
  /// their members by the names of the translation, in nested values too.
  /// </summary>
  /// <param name="node">The value; changed in place.</param>
  /// <returns>The value.</returns>
  public static JsonNode? Named(JsonNode? node) {
    switch (node) {
      case JsonObject value:
        if (value["t"] is JsonValue kind && kind.TryGetValue<string>(out var text) && text == "instance" && value["steps"] is JsonArray steps)
          foreach (var step in steps.OfType<JsonObject>())
            foreach (var key in new[] { "set", "call" })
              if (step[key] is JsonValue name && name.TryGetValue<string>(out var member))
                step[key] = Member(member);

        foreach (var (_, child) in value.ToList())
          Named(child);
        break;
      case JsonArray items:
        foreach (var child in items)
          Named(child);
        break;
    }

    return node;
  }

  /// <summary>The outcomes of <see cref="Results"/> by the position of the vector; a line that is no outcome is left out.</summary>
  /// <param name="text">The text of the file.</param>
  public static IReadOnlyDictionary<int, (bool Passed, string Message)> ReadResults(string text) {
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
  /// Why the driver gave no outcome: the last line of Python's traceback - the error that stopped
  /// the import of the translation - or the first line of what it wrote when there is none.
  /// </summary>
  /// <param name="text">What Python wrote on standard error and standard output.</param>
  public static string FirstError(string text) {
    var lines = text.Split('\n').Select(line => line.TrimEnd()).Where(line => line.Trim().Length > 0).ToList();
    if (lines.FindIndex(line => line.StartsWith("Traceback ", StringComparison.Ordinal)) is var start and >= 0) {
      var error = lines.Skip(start + 1).LastOrDefault(line => !line.StartsWith(' ') && !line.StartsWith('\t'));
      // A syntax error names its file and line above the message.
      var place = lines.Skip(start + 1).LastOrDefault(line => line.TrimStart().StartsWith("File \"", StringComparison.Ordinal));
      if (error is not null)
        return place is not null && error.StartsWith("SyntaxError", StringComparison.Ordinal) ? $"{error} ({Place(place)})" : error;
    }

    return lines.FirstOrDefault()?.Trim() ?? "no output";
  }

  /// <summary>The file name and line of a frame of a traceback, <c>File "/x/y.py", line 3</c>.</summary>
  private static string Place(string frame) {
    var text = frame.Trim();
    var open = text.IndexOf('"', StringComparison.Ordinal);
    var close = text.IndexOf('"', open + 1);
    var file = close > open ? Path.GetFileName(text[(open + 1)..close]) : text;
    var line = text.IndexOf(", line ", StringComparison.Ordinal);
    if (line < 0)
      return file;

    var number = new string([.. text[(line + 7)..].TakeWhile(char.IsAsciiDigit)]);
    return $"{file}:{number}";
  }

}
