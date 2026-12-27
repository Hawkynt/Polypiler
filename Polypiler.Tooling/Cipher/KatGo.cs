using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Polypiler.Core.Frontends.Go.Syntax;

namespace Polypiler.Tooling.Cipher;

/// <summary>
/// The known-answer tests of a translation to Go: a test file, <c>kat_test.go</c>, of the translated
/// package itself, and the vectors it runs, <c>kats.json</c>. Go reflects over values but cannot list
/// the variables of a package, so their names are read from the parsed files and written into the test
/// file; it finds the registered algorithm in the slice one of them holds, sets properties and calls
/// methods by name and gives every recorded value as the declared Go type. It writes one JSON line per
/// vector to <c>results.jsonl</c> as soon as the vector is done, so that the vectors before a hang or a
/// fatal error still count.
/// </summary>
public static partial class KatGo {

  /// <summary>The folder below the target's folder the translated package is written to.</summary>
  public const string Sources = "src";

  /// <summary>The test file.</summary>
  public const string TestFile = "kat_test.go";

  /// <summary>The vectors.</summary>
  public const string Vectors = "kats.json";

  /// <summary>The outcomes the test file writes, one JSON object per line.</summary>
  public const string Results = "results.jsonl";

  /// <summary>The go the tests run on, as the pinned toolchain installs it (<c>tooling/toolchains.lock</c>).</summary>
  public const string Executable = "go";

  private const string TemplatePackage = "package katpackage\n";

  private static readonly JsonSerializerOptions _json = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  /// <summary>Writes the test file and the vectors into the folder of a translated package.</summary>
  /// <param name="package">The folder of the package.</param>
  /// <param name="checkable">The vectors a translation can be checked on.</param>
  /// <returns>The name of every vector, in the order of <c>kats.json</c>.</returns>
  public static IReadOnlyList<string> Write(string package, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    Directory.CreateDirectory(package);
    var sources = Directory.EnumerateFiles(package, "*.go").Where(file => Path.GetFileName(file) != TestFile).Order(StringComparer.Ordinal).Select(File.ReadAllText).ToList();
    File.WriteAllText(Path.Combine(package, TestFile), TestSource(sources));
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

    File.WriteAllText(Path.Combine(package, Vectors), vectors.ToJsonString(_json) + "\n");
    return ids;
  }

  /// <summary>A step in the form the recording has it, as the steps of an instance inside a value are.</summary>
  private static JsonNode Step(KatStep step) {
    var values = step.Values.Select(value => JsonNode.Parse(value.Json.GetRawText())).ToArray();
    return step.IsCall
      ? new JsonObject { ["call"] = step.Name, ["args"] = new JsonArray(values) }
      : new JsonObject { ["set"] = step.Name, ["value"] = values[0] };
  }

  /// <summary>The text of the test file for a package: the fixed driver under the package's name, then a pointer to each of its variables.</summary>
  /// <param name="sources">The texts of the package's files. One that does not parse is left out: the compiler says what is wrong with it.</param>
  public static string TestSource(IEnumerable<string> sources) {
    ArgumentNullException.ThrowIfNull(sources);
    var name = "main";
    var variables = new List<string>();
    foreach (var source in sources) {
      try {
        var file = GoParser.ParseFileOnItsOwnStack(new GoSource(source));
        name = file.Node("Name")!.Text("Name")!;
        variables.AddRange(file.Nodes("Decls").Where(declaration => declaration.Is("GenDecl") && declaration.Text("Tok") == "var")
          .SelectMany(declaration => declaration.Nodes("Specs")).SelectMany(spec => spec.Nodes("Names")).Select(variable => variable.Text("Name")!).Where(variable => variable != "_"));
      } catch (Exception exception) when (exception is GoSyntaxException or GoNestingException) {
        // go test reports the error with its position.
      }
    }

    return KatHarness.Template("kat_test.go.txt").ReplaceLineEndings("\n").Replace(TemplatePackage, $"package {name}\n", StringComparison.Ordinal)
      + "// katGlobals are the variables of the package, one of which is the registry.\nvar katGlobals = []any{"
      + (variables.Count == 0 ? "" : "\n" + string.Concat(variables.Select(variable => $"\t&{variable},\n")))
      + "}\n";
  }

  /// <summary>The outcomes of <see cref="Results"/> by the position of the vector; a line that is no outcome is left out.</summary>
  /// <param name="text">The text of the file.</param>
  public static IReadOnlyDictionary<int, (bool Passed, string Message)> ReadResults(string text) => KatPerl.ReadResults(text);

  /// <summary>
  /// Why the tests gave no outcome: the first message of the compiler, <c>undefined: x</c> of
  /// <c>./a.go:3:9: undefined: x</c>; else the panic or the fatal error that ended the package before
  /// its tests; else the first line that is no heading of a package.
  /// </summary>
  /// <param name="text">What go wrote on standard error and standard output.</param>
  public static string FirstError(string text) {
    ArgumentNullException.ThrowIfNull(text);
    if (CompilerLine().Match(text) is { Success: true } error)
      return error.Groups["message"].Value.Trim();

    return Stop(text) ?? text.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0 && !line.StartsWith('#')) ?? "no output";
  }

  /// <summary>The panic or the fatal error that ended the test program, <c>fatal error: stack overflow</c>; <see langword="null"/> where it ended on its own.</summary>
  /// <param name="text">What go wrote on standard error and standard output.</param>
  public static string? Stop(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return StopLine().Match(text) is { Success: true } stop ? stop.Value.Trim() : null;
  }

  [GeneratedRegex(@"^[^\s:][^\n]*?\.go:\d+(?::\d+)?: (?<message>[^\n]+)", RegexOptions.Multiline)]
  private static partial Regex CompilerLine();

  [GeneratedRegex(@"^(?:panic|fatal error): [^\n]+", RegexOptions.Multiline)]
  private static partial Regex StopLine();

}
