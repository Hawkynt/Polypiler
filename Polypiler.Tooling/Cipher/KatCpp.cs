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
/// The known-answer tests of a translation to C++ (#3203): a driver, <c>kat.cpp</c>, that includes the
/// translated files, and the vectors it runs, <c>kats.txt</c>. C++ has no reflection, so the driver
/// lists the classes of the translation, its variables and the members the vectors name; their C++
/// names are read from the translated files, and templates give every recorded value as the type a
/// member declares. The registry is a variable of an unnamed namespace, which only a file that includes
/// the translation can name. It writes one JSON line per vector to <c>results.jsonl</c> as soon as the
/// vector is done, so that the vectors before a hang or a signal still count.
/// </summary>
public static partial class KatCpp {

  /// <summary>The folder below the target's folder the translation is written to.</summary>
  public const string Sources = "src";

  /// <summary>The driver.</summary>
  public const string Driver = "kat.cpp";

  /// <summary>The vectors, as words between white space.</summary>
  public const string Vectors = "kats.txt";

  /// <summary>The outcomes the driver writes, one JSON object per line.</summary>
  public const string Results = "results.jsonl";

  /// <summary>The program g++ makes of the driver.</summary>
  public const string Program = "kat";

  /// <summary>What every test calls.</summary>
  private static readonly string[] _called = ["CreateInstance", "Feed", "Result"];

  /// <summary>The words that stand where a member's name does in a declaration and are none.</summary>
  private static readonly HashSet<string> _words = new(StringComparer.Ordinal) {
    "bool", "char", "const", "default", "delete", "double", "final", "float", "int", "noexcept", "override", "void"
  };

  /// <summary>The command that builds the driver: g++ with its messages in English, which the harness reads.</summary>
  /// <param name="folder">The target's folder.</param>
  public static IReadOnlyList<string> Build(string folder)
    => ["env", "LC_ALL=C", "g++", "-std=c++20", "-O2", "-w", "-fmax-errors=1", "-o", Path.Combine(folder, Program), Path.Combine(folder, Driver)];

  /// <summary>Writes the driver and the vectors into a folder.</summary>
  /// <param name="folder">The target's folder, which holds the translation in <see cref="Sources"/>.</param>
  /// <param name="checkable">The vectors a translation can be checked on.</param>
  /// <returns>The name of every vector, in the order of <see cref="Vectors"/>.</returns>
  public static IReadOnlyList<string> Write(string folder, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    var sources = Path.Combine(folder, Sources);
    Directory.CreateDirectory(sources);
    var files = Directory.EnumerateFiles(sources).Order(StringComparer.Ordinal).ToDictionary(file => Path.GetFileName(file), File.ReadAllText, StringComparer.Ordinal);
    File.WriteAllText(Path.Combine(folder, Driver), DriverSource(files, checkable.SelectMany(entry => entry.Vector.Steps.SelectMany(Names).Concat(entry.Vector.Input.Steps.SelectMany(Names)))));

    var text = new StringBuilder();
    Line(text, checkable.Count.ToString(CultureInfo.InvariantCulture));
    foreach (var (algorithm, vector) in checkable) {
      Line(text, Hex(algorithm.Name), Flag(vector.Inverse));
      Append(text, vector.Steps);
      Append(text, vector.Input);
      Line(text, "x" + Convert.ToHexStringLower(vector.Answer!.Bytes!));
    }

    File.WriteAllText(Path.Combine(folder, Vectors), text.ToString());
    return [.. checkable.Select(entry => KatRustCrate.Id(entry.Algorithm, entry.Vector))];
  }

  /// <summary>The text of the driver: the translation, the fixed driver, then what of the translation the vectors reach.</summary>
  /// <param name="files">The texts of the translated files by their names.</param>
  /// <param name="names">The JavaScript names of the members the vectors set and call.</param>
  public static string DriverSource(IReadOnlyDictionary<string, string> files, IEnumerable<string> names) {
    ArgumentNullException.ThrowIfNull(files);
    ArgumentNullException.ThrowIfNull(names);
    var classes = new List<string>();
    var variables = new List<string>();
    var members = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
    foreach (var (name, text) in files.Where(file => file.Key.EndsWith(".hpp", StringComparison.Ordinal))) {
      var scope = Scope(text);
      classes.AddRange(ClassLine().Matches(text).Select(match => $"{scope}::{match.Groups["name"].Value}"));
      foreach (var member in MemberName().Matches(text).Select(match => match.Groups["name"].Value).Where(member => !_words.Contains(member))) {
        if (!members.TryGetValue(Key(member), out var spelled))
          members[Key(member)] = spelled = new(StringComparer.Ordinal);
        spelled.Add(member);
      }
    }

    foreach (var (name, text) in files.Where(file => file.Key.EndsWith(".cpp", StringComparison.Ordinal))) {
      var scope = Scope(text);
      variables.AddRange(VariableLine().Matches(text).Select(match => $"{scope}::{match.Groups["name"].Value}"));
    }

    var source = new StringBuilder();
    foreach (var name in files.Keys.Where(name => name.EndsWith(".cpp", StringComparison.Ordinal)))
      source.Append("#include \"").Append(Sources).Append('/').Append(name).Append("\"\n");
    source.Append(KatHarness.Template("kat.cpp.txt").ReplaceLineEndings("\n"));
    source.Append("// What of the translation the vectors reach.\nnamespace kat {\n\n");

    var declared = new Dictionary<string, string>(StringComparer.Ordinal);
    string Declared(string member) {
      if (!declared.TryGetValue(member, out var type)) {
        declared[member] = type = $"Member{declared.Count}";
        source.Append(CultureInfo.InvariantCulture, $"KAT_MEMBER({type}, {member})\n");
      }

      return type;
    }

    string Member(string name) {
      if (!members.TryGetValue(Key(name), out var spelled))
        return "NoMember";
      // The emitter writes members in lower case: a spelling with a capital is a class, whose constructor KeySize stands
      // beside a field key_size (#3322), or a type parameter, as the K of a map beside a field k. The names of two
      // classes may differ in underscores alone; the shortest is the plain one.
      return Declared(spelled.MinBy(candidate => (candidate.Any(char.IsAsciiLetterUpper), candidate.Length))!);
    }

    // Where a class has a property key and a method setKey, the setter of the property is set_key and the method set_key_2 (#3385).
    string Second(string name) {
      if (!SetterName().IsMatch(name) || !members.ContainsKey(Key("get" + name[3..])) || !members.TryGetValue(Key(name), out var first) || !members.TryGetValue(Key(name) + "2", out var second))
        return "NoMember";
      return first.Select(plain => plain + "_2").FirstOrDefault(second.Contains) is { } member ? Declared(member) : "NoMember";
    }

    var cases = new StringBuilder();
    foreach (var name in _called.Concat(names).Distinct(StringComparer.Ordinal)) {
      var member = Member(name);
      cases.Append(CultureInfo.InvariantCulture, $"  if (name == {Literal(name)})\n    return function(Named<{member}, {Member("set_" + name)}, {Member("get_" + name)}, {member}, {Member($"set_{name}_number")}, {Second(name)}>{{}});\n");
    }

    source.Append("\ntemplate <class F>\nvoid with_members(std::string_view name, F&& function) {\n").Append(cases).Append("  function(Named<NoMember, NoMember, NoMember, NoMember, NoMember, NoMember>{});\n}\n\n");
    source.Append("template <class F>\nvoid with_globals(F&& function) {\n").Append(string.Concat(variables.Select(variable => $"  function({variable});\n"))).Append("}\n\n");
    source.Append("using Classes = List<").AppendJoin(", ", classes).Append(">;\n\n");
    source.Append("template <class S>\nObject object_from(const std::shared_ptr<S>& pointer) {\n  return object_among(pointer, Classes{});\n}\n\n");
    source.Append("template <class F>\nvoid visit(const Object& object, F&& function) {\n  visit(object, std::forward<F>(function), Classes{});\n}\n\n");
    return source.Append("} // namespace kat\n\nint main(int, char** arguments) {\n  return kat::run(arguments[1], arguments[2]);\n}\n").ToString();
  }

  /// <summary>The outcomes of <see cref="Results"/> by the position of the vector; a line that is no outcome is left out.</summary>
  /// <param name="text">The text of the file.</param>
  public static IReadOnlyDictionary<int, (bool Passed, string Message)> ReadResults(string text) => KatPerl.ReadResults(text);

  /// <summary>Why the driver was not built: the first message of the compiler or the linker, else the first line, without folders that differ from run to run.</summary>
  /// <param name="text">What g++ wrote on standard error and standard output.</param>
  public static string FirstError(string text) {
    ArgumentNullException.ThrowIfNull(text);
    if (ErrorLine().Match(text) is { Success: true } error)
      return error.Groups["message"].Value.Trim();

    return text.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? "no output";
  }

  /// <summary>
  /// What ended the program: the exception nothing caught, <c>std::runtime_error: no tables</c>, else the
  /// signal, else the exit code; <see langword="null"/> where it ended on its own.
  /// </summary>
  /// <param name="exitCode">The exit code; 128 and the number of the signal after one.</param>
  /// <param name="error">What the program wrote on standard error.</param>
  public static string? Stop(int exitCode, string error) {
    ArgumentNullException.ThrowIfNull(error);
    if (exitCode == 0)
      return null;
    if (Terminated().Match(error) is { Success: true } thrown)
      return thrown.Groups["type"].Value + (thrown.Groups["what"].Success ? $": {thrown.Groups["what"].Value.Trim()}" : "");

    return exitCode switch {
      128 + 6 => "SIGABRT",
      128 + 8 => "SIGFPE",
      128 + 9 => "SIGKILL",
      128 + 11 => "SIGSEGV",
      _ => string.Create(CultureInfo.InvariantCulture, $"exit code {exitCode}")
    };
  }

  /// <summary>A name without case and underscores, by which a JavaScript name and its C++ name meet.</summary>
  private static string Key(string name) => name.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();

  /// <summary>The name of a method that sets something, as the setter of a property in C++.</summary>
  [GeneratedRegex("^set[A-Z]")]
  private static partial Regex SetterName();

  private static string Scope(string text) => NamespaceLine().Match(text) is { Success: true } match ? "::" + match.Groups["name"].Value : "";

  /// <summary>The names a step reaches, those of the steps of the instances its values hold included.</summary>
  private static IEnumerable<string> Names(KatStep step) => step.Values.SelectMany(Names).Prepend(step.Name);

  private static IEnumerable<string> Names(KatValue value) => value.Kind switch {
    "instance" => value.Steps.SelectMany(Names),
    "array" => value.Json.GetProperty("v").EnumerateArray().SelectMany(item => Names(KatValue.Of(item))),
    _ => []
  };

  // --- the vectors as words -------------------------------------------------------------------

  private static void Line(StringBuilder text, params string[] words) => text.AppendJoin(' ', words).Append('\n');

  private static void Append(StringBuilder text, IReadOnlyList<KatStep> steps) {
    Line(text, steps.Count.ToString(CultureInfo.InvariantCulture));
    foreach (var step in steps) {
      Line(text, step.IsCall ? "call" : "set", Hex(step.Name), step.Values.Count.ToString(CultureInfo.InvariantCulture));
      foreach (var value in step.Values)
        Append(text, value);
    }
  }

  private static void Append(StringBuilder text, KatValue value) {
    JsonElement Held() => value.Json.GetProperty("v");
    switch (value.Kind) {
      case "bytes":
        Line(text, "bytes", "x" + Held().GetString());
        break;
      case "string":
        var units = Held().GetString()!;
        Line(text, units.All(unit => unit <= 0xFF) ? ["string", Hex(units)] : ["wide-string", "x" + string.Concat(units.Select(unit => ((int)unit).ToString("x4", CultureInfo.InvariantCulture)))]);
        break;
      case "number" or "bigint":
        Line(text, value.Kind, Number(Held()));
        break;
      case "bool":
        Line(text, "bool", Flag(Held().GetBoolean()));
        break;
      case "typed":
        Line(text, "typed", Held().GetArrayLength().ToString(CultureInfo.InvariantCulture));
        foreach (var item in Held().EnumerateArray())
          Line(text, "number", Number(item));
        break;
      case "array":
        Line(text, "array", Held().GetArrayLength().ToString(CultureInfo.InvariantCulture));
        foreach (var item in Held().EnumerateArray())
          Append(text, KatValue.Of(item));
        break;
      case "instance":
        Line(text, "instance", Hex(value.Json.GetProperty("algorithm").GetString()!), Flag(value.Json.GetProperty("inverse").GetBoolean()));
        Append(text, value.Steps);
        break;
      default:
        // null and undefined have no value; a kind the driver does not know is refused by its name.
        Line(text, value.Kind);
        break;
    }
  }

  /// <summary>A recorded number: JSON's own, or the text of one JSON has none for (NaN, Infinity, -0) and of a bigint.</summary>
  private static string Number(JsonElement json) => json.ValueKind == JsonValueKind.String ? json.GetString()! : json.GetRawText();

  private static string Flag(bool value) => value ? "1" : "0";

  /// <summary>A text in hexadecimal, a byte per code unit, behind an x so that an empty one is a word too.</summary>
  private static string Hex(string text) => "x" + Convert.ToHexStringLower([.. text.Select(unit => (byte)unit)]);

  private static string Literal(string text) => "\"" + text.Replace("\\", @"\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

  [GeneratedRegex(@"^namespace (?<name>\w+(?:::\w+)*) \{", RegexOptions.Multiline)]
  private static partial Regex NamespaceLine();

  /// <summary>The first line of a class definition, not of a declaration and not of a class template.</summary>
  [GeneratedRegex(@"(?<!>\s*)^(?:class|struct) (?<name>\w+)[^;\n]*\{", RegexOptions.Multiline)]
  private static partial Regex ClassLine();

  /// <summary>A name in front of a parameter list, an initial value or the end of a declaration.</summary>
  [GeneratedRegex(@"\b(?<name>[A-Za-z_]\w*)(?=\(|\{|;| = )")]
  private static partial Regex MemberName();

  /// <summary>A variable of a namespace, which the emitter writes at the start of a line: a type, a name, then its initial value or nothing.</summary>
  [GeneratedRegex(@"^(?!using |return |namespace |class |struct |enum |extern |template )[A-Za-z_][^\n()=;{}]*[ >&*](?<name>ply_g_\w+)(?= = |\{|;)", RegexOptions.Multiline)]
  private static partial Regex VariableLine();

  [GeneratedRegex(@"(?:^|: )(?:fatal )?error: (?<message>[^\n]+)|(?<message>undefined reference to [^\n]+)", RegexOptions.Multiline)]
  private static partial Regex ErrorLine();

  [GeneratedRegex(@"^terminate called after throwing an instance of '(?<type>[^\n]+)'(?:\r?\n\s*what\(\):\s*(?<what>[^\n]*))?", RegexOptions.Multiline)]
  private static partial Regex Terminated();

}
