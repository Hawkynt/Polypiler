using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Polypiler.Tooling.Cipher;

/// <summary>
/// The known-answer tests of a translation to JVM bytecode (#2911): a driver, one Java source file the
/// JDK's launcher compiles and runs, and the vectors it runs, <c>kats.json</c>. The driver loads every
/// class of the translated jar, finds the registered algorithm in the list a static field holds, sets
/// properties and calls methods by name and gives every recorded value as the declared type; where the
/// class file does not say what a list holds, it tries the boxes the backend uses. It writes one JSON
/// line per vector to <c>results.jsonl</c> as soon as the vector is done.
/// </summary>
public static class KatJvm {

  /// <summary>The folder below the target's folder the jar is written to.</summary>
  public const string Sources = "src";

  /// <summary>The driver.</summary>
  public const string Driver = "PolypilerKat.java";

  /// <summary>The vectors.</summary>
  public const string Vectors = "kats.json";

  /// <summary>The outcomes the driver writes, one JSON object per line.</summary>
  public const string Results = "results.jsonl";

  /// <summary>The variable that names the JDK, as the toolchain lock has it.</summary>
  public const string HomeVariable = "JAVA_HOME";

  private const string ErrorMarker = "kat: ";

  private static readonly JsonSerializerOptions _json = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  /// <summary>The java the tests run on: that of the JDK a folder holds, else the one of <c>PATH</c>.</summary>
  /// <param name="home">The value of <see cref="HomeVariable"/>.</param>
  public static string Executable(string? home) => string.IsNullOrWhiteSpace(home) ? "java" : Path.Combine(home, "bin", "java");

  /// <summary>Writes the driver and the vectors into a folder.</summary>
  /// <param name="folder">The target's folder, which holds the translation in <see cref="Sources"/>.</param>
  /// <param name="checkable">The vectors a translation can be checked on.</param>
  /// <returns>The name of every vector, in the order of <c>kats.json</c>.</returns>
  public static IReadOnlyList<string> Write(string folder, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, Driver), KatHarness.Template(Driver + ".txt"));
    var ids = new List<string>();
    var vectors = new JsonArray();
    foreach (var (algorithm, vector) in checkable) {
      var id = KatRustCrate.Id(algorithm, vector);
      ids.Add(id);
      vectors.Add(new JsonObject {
        ["id"] = id,
        ["algorithm"] = algorithm.Name,
        ["inverse"] = vector.Inverse,
        ["steps"] = new JsonArray([.. vector.Steps.Select(Step)]),
        ["input"] = JsonNode.Parse(vector.Input.Json.GetRawText()),
        ["answer"] = Convert.ToHexStringLower(vector.Answer!.Bytes!)
      });
    }

    File.WriteAllText(Path.Combine(folder, Vectors), vectors.ToJsonString(_json) + "\n");
    return ids;
  }

  /// <summary>A step in the form the recording has it, as the steps of an instance inside a value are.</summary>
  private static JsonNode Step(KatStep step) {
    var values = step.Values.Select(value => JsonNode.Parse(value.Json.GetRawText())).ToArray();
    return step.IsCall
      ? new JsonObject { ["call"] = step.Name, ["args"] = new JsonArray(values) }
      : new JsonObject { ["set"] = step.Name, ["value"] = values[0] };
  }

  /// <summary>The outcomes of <see cref="Results"/> by the position of the vector; a line that is no outcome is left out.</summary>
  /// <param name="text">The text of the file.</param>
  public static IReadOnlyDictionary<int, (bool Passed, string Message)> ReadResults(string text) => KatPerl.ReadResults(text);

  /// <summary>
  /// Why the driver gave no outcome: what the JVM threw while the classes were loaded, as the driver
  /// reports it; else the first line java wrote.
  /// </summary>
  /// <param name="text">What java wrote on standard error and standard output.</param>
  public static string FirstError(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var lines = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
    return lines.FirstOrDefault(line => line.StartsWith(ErrorMarker, StringComparison.Ordinal))?[ErrorMarker.Length..] ?? lines.FirstOrDefault() ?? "no output";
  }

}
