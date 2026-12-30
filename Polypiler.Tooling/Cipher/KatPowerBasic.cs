using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Polypiler.Tooling.Cipher;

/// <summary>
/// The known-answer tests of a translation to PowerBASIC (#2821). A DOS program cannot reflect over what
/// it holds, so the vectors are not read at run time: a JavaScript driver, <see cref="Driver"/>, spells
/// every vector out as code - find the algorithm, make the instance, set and call what the vector
/// configures, feed the input, compare the result with the answer - and is translated together with the
/// algorithm file. <see cref="Export"/> runs every vector in order and prints one line for each,
/// <c>KAT &lt;index&gt; pass</c>, <c>KAT &lt;index&gt; fail</c> or <c>KAT &lt;index&gt; error &lt;message&gt;</c>, so that
/// one program run, one emulator start, checks the whole file. Every value that is not a scalar is a
/// constant of its own before it is used, as PowerBASIC evaluates no statement inside an expression.
/// </summary>
public static partial class KatPowerBasic {

  /// <summary>The driver, in the folder <c>entry</c> of the target's folder.</summary>
  public const string Driver = "katrun.js";

  /// <summary>The function of the driver that runs every vector.</summary>
  public const string Export = "katRun";

  /// <summary>The program the translation and its main part make, the one file <c>pbc</c> builds.</summary>
  public const string Program = "KAT.BAS";

  /// <summary>Writes the driver of the vectors into the folder <c>entry</c> of a target's folder.</summary>
  /// <param name="folder">The target's folder.</param>
  /// <param name="corpus">The Cipher folder of the pinned corpus, which holds <c>AlgorithmFramework.js</c>.</param>
  /// <param name="files">The algorithm files the driver requires, below <c>algorithms/</c>: the file itself first.</param>
  /// <param name="checkable">The vectors a translation can be checked on.</param>
  /// <returns>The driver's path.</returns>
  public static string Write(string folder, string corpus, IReadOnlyList<string> files, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    var entry = Path.Combine(folder, "entry", Driver);
    Directory.CreateDirectory(Path.GetDirectoryName(entry)!);
    string Relative(string path) => JsonSerializer.Serialize(Path.GetRelativePath(Path.GetDirectoryName(entry)!, path).Replace(Path.DirectorySeparatorChar, '/'));

    var text = new StringBuilder();
    text.Append("const AlgorithmFramework = require(").Append(Relative(Path.Combine(corpus, "AlgorithmFramework.js"))).Append(");\n");
    foreach (var file in files)
      text.Append("require(").Append(Relative(Path.Combine(corpus, "algorithms", file.Replace('/', Path.DirectorySeparatorChar)))).Append(");\n");
    text.Append(Script(checkable));
    File.WriteAllText(entry, text.ToString());
    return entry;
  }

  /// <summary>The functions of the driver: the comparison, two functions per vector - the vector and the try that prints its outcome -, <see cref="Export"/> and the export itself.</summary>
  /// <param name="checkable">The vectors.</param>
  public static string Script(IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    var text = new StringBuilder();
    text.Append("""

      function katSame(actual, expected) {
        if (actual.length !== expected.length)
          return false;
        for (let i = 0; i < expected.length; ++i)
          if (actual[i] !== expected[i])
            return false;
        return true;
      }

      """);
    for (var index = 0; index < checkable.Count; ++index) {
      var (algorithm, vector) = checkable[index];
      var lines = new List<string>();
      var instance = Instance(algorithm.Name, vector.Inverse, vector.Steps, lines);
      var input = Value(vector.Input, lines);
      var answer = Value(vector.Answer!, lines);
      text.Append(CultureInfo.InvariantCulture, $"\nfunction katVector{index}() {{\n");
      foreach (var line in lines)
        text.Append("  ").Append(line).Append('\n');
      text.Append(CultureInfo.InvariantCulture, $"  {instance}.Feed({input});\n  const actual = {instance}.Result();\n  return katSame(actual, {answer});\n}}\n");
      // Each vector's try is a function of its own: one procedure with a handler per vector builds in time
      // that grows faster than the vectors with PB-Compiler's optimizer (#3742).
      var number = index.ToString(CultureInfo.InvariantCulture);
      text.Append(CultureInfo.InvariantCulture, $"\nfunction katCheck{number}() {{\n  try {{\n    console.log(\"KAT {number} \" + (katVector{number}() ? \"pass\" : \"fail\"));\n  }} catch (e) {{\n    console.log(\"KAT {number} error \" + e.message);\n  }}\n}}\n");
    }

    text.Append(CultureInfo.InvariantCulture, $"\nfunction {Export}() {{\n");
    for (var index = 0; index < checkable.Count; ++index)
      text.Append(CultureInfo.InvariantCulture, $"  katCheck{index}();\n");

    text.Append(CultureInfo.InvariantCulture, $"}}\n\nmodule.exports = {{ {Export} }};\n");
    return text.ToString();
  }

  /// <summary>Makes an instance of a registered algorithm and configures it as the steps say; the constant that holds it.</summary>
  private static string Instance(string algorithm, bool inverse, IReadOnlyList<KatStep> steps, List<string> lines) {
    var found = Constant($"AlgorithmFramework.Find({JsonSerializer.Serialize(algorithm)})", lines);
    var instance = Constant($"{found}.CreateInstance({(inverse ? "true" : "false")})", lines);
    foreach (var step in steps) {
      var values = step.Values.Select(value => Value(value, lines)).ToList();
      lines.Add(step.IsCall ? $"{instance}.{step.Name}({string.Join(", ", values)});" : $"{instance}.{step.Name} = {values[0]};");
    }

    return instance;
  }

  /// <summary>A recorded value as JavaScript: a scalar as its literal, anything else as the constant that holds it.</summary>
  /// <exception cref="FormatException">The value is an object or a function, which have no form outside node.</exception>
  public static string Value(KatValue value, List<string> lines) {
    var json = value.Json;
    return value.Kind switch {
      "null" => "null",
      "undefined" => "undefined",
      "bool" => json.GetProperty("v").GetBoolean() ? "true" : "false",
      "number" => Number(json.GetProperty("v")),
      "bigint" => json.GetProperty("v").GetString() + "n",
      "string" => JsonSerializer.Serialize(json.GetProperty("v").GetString()),
      "bytes" => Constant(Typed(json.TryGetProperty("typed", out var typed) ? typed.GetString() : null, Bytes(value.Bytes!)), lines),
      "typed" => Constant(Typed(json.GetProperty("kind").GetString(), string.Join(", ", json.GetProperty("v").EnumerateArray().Select(Element))), lines),
      "array" => Constant($"[{string.Join(", ", json.GetProperty("v").EnumerateArray().Select(item => Value(KatValue.Of(item), lines)))}]", lines),
      "instance" => Instance(json.GetProperty("algorithm").GetString()!, json.GetProperty("inverse").GetBoolean(), value.Steps, lines),
      _ => throw new FormatException($"a recorded value of the kind '{value.Kind}' cannot be given to the translation")
    };
  }

  private static string Bytes(byte[] bytes) => string.Join(", ", bytes.Select(item => "0x" + item.ToString("x2", CultureInfo.InvariantCulture)));

  private static string Typed(string? kind, string items) => kind is null ? $"[{items}]" : $"new {kind}([{items}])";

  /// <summary>An element of a typed array: a number, or the digits of a BigInt as a string.</summary>
  private static string Element(JsonElement item) => item.ValueKind == JsonValueKind.String ? item.GetString() + "n" : item.GetRawText();

  /// <summary>A number: its JSON, or <c>NaN</c>, <c>Infinity</c> and <c>-Infinity</c>, which the recording holds as strings.</summary>
  private static string Number(JsonElement number) => number.ValueKind == JsonValueKind.String ? number.GetString()! : number.GetRawText();

  private static string Constant(string value, List<string> lines) {
    var name = "v" + lines.Count(line => line.StartsWith("const ", StringComparison.Ordinal)).ToString(CultureInfo.InvariantCulture);
    lines.Add($"const {name} = {value};");
    return name;
  }

  /// <summary>
  /// The metastatement that keeps the program an MZ executable: <c>pbc --optimize</c> makes a self-contained
  /// program a COM file otherwise, whose code, data and stack must share one 64 KiB segment (#3743).
  /// </summary>
  public const string CompileExe = "$COMPILE EXE";

  /// <summary>
  /// The program <c>pbc</c> builds: <see cref="CompileExe"/>, the translation's files, with CR LF line ends, and a main part that
  /// calls <see cref="Export"/> by the name the translation declares it with; <see langword="null"/> when
  /// the translation declares no such procedure.
  /// </summary>
  /// <param name="files">The text of every <c>.BAS</c> file of the translation.</param>
  public static string? Source(IReadOnlyList<string> files) {
    var module = string.Join("\n", files).ReplaceLineEndings("\n");
    var declared = DeclaredSub().Matches(module).Select(match => match.Groups["name"].Value).FirstOrDefault(name => string.Equals(name, Export, StringComparison.OrdinalIgnoreCase));
    return declared is null ? null : ($"{CompileExe}\n" + module.TrimEnd('\n') + $"\n\nCALL {declared}\nEND\n").Replace("\n", "\r\n", StringComparison.Ordinal);
  }

  /// <summary>The outcomes of the lines the program printed, by the position of the vector; a line that is no outcome is left out.</summary>
  /// <param name="output">What the program printed.</param>
  public static IReadOnlyDictionary<int, (bool Passed, string Message)> ReadResults(string output) {
    ArgumentNullException.ThrowIfNull(output);
    var outcomes = new Dictionary<int, (bool, string)>();
    foreach (Match match in OutcomeLine().Matches(output.ReplaceLineEndings("\n"))) {
      var index = int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture);
      outcomes[index] = match.Groups["outcome"].Value switch {
        "pass" => (true, ""),
        "fail" => (false, "the result differs from the answer"),
        _ => (false, "threw: " + match.Groups["message"].Value.Trim())
      };
    }

    return outcomes;
  }

  /// <summary>The first line the program printed that is no outcome, trimmed; <see langword="null"/> when there is none.</summary>
  /// <param name="output">What the program printed.</param>
  public static string? Other(string output)
    => output.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0 && !OutcomeLine().IsMatch(line));

  [GeneratedRegex(@"^\s*DECLARE\s+SUB\s+(?<name>[A-Za-z][A-Za-z0-9]*)\s*\(\s*\)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
  private static partial Regex DeclaredSub();

  [GeneratedRegex(@"^KAT (?<index>[0-9]{1,9}) (?<outcome>pass|fail|error)(?: (?<message>.*))?$", RegexOptions.Multiline)]
  private static partial Regex OutcomeLine();

}
