using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript.Syntax;
using Polypiler.Core.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>Temporary: measures the owned parser against the sealed golden trees (#1679).</summary>
[TestFixture]
[Explicit("temp-parity")]
internal static class TempOwnedParity1679 {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string Trees = Path.Combine(Fixtures, "javascript", "golden", "trees");

  private static readonly HashSet<string> _skipped = new(StringComparer.Ordinal) {
    "Type", "TypeText", "Range", "RangeRef", "LocationRef", "ChildNodes", "UserData", "Length"
  };

  private const char Newline = '\n';

  [Test]
  public static void AllFixturesAgainstGoldens() {
    var report = new List<string>();
    var mismatches = 0;
    foreach (var name in Directory.EnumerateFiles(Fixtures, "*.js", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal)) {
      var source = File.ReadAllText(Path.Combine(Fixtures, name));
      string outcome;
      try {
        outcome = OwnedOutcome(source);
      } catch (Exception exception) {
        outcome = "CRASH: " + exception.GetType().Name + " " + exception.Message.Split('\n')[0];
      }

      var recorded = File.ReadAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden")).ReplaceLineEndings("\n");
      if (outcome == recorded) {
        report.Add("OK   " + name);
        continue;
      }

      ++mismatches;
      report.Add("FAIL " + name);
      var owned = outcome.Split('\n');
      var golden = recorded.Split('\n');
      for (var line = 0; line < Math.Max(owned.Length, golden.Length); ++line) {
        var a = line < owned.Length ? owned[line] : "<ends>";
        var b = line < golden.Length ? golden[line] : "<ends>";
        if (a != b) {
          report.Add($"     line {line + 1}");
          report.Add("     owned : " + a);
          report.Add("     golden: " + b);
          break;
        }
      }
    }

    File.WriteAllLines("/home/hawky/tmp/js1679/parity.txt", report);
    var details = new List<string>();
    foreach (var name in Directory.EnumerateFiles(Fixtures, "*.js", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal)) {
      var source = File.ReadAllText(Path.Combine(Fixtures, name));
      string outcome;
      try {
        outcome = OwnedOutcome(source);
      } catch (Exception exception) {
        outcome = "CRASH: " + exception.GetType().Name + " " + exception.Message.Split('\n')[0];
      }

      var recorded = File.ReadAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden")).ReplaceLineEndings("\n");
      if (outcome == recorded)
        continue;

      details.Add("======== " + name);
      var owned = outcome.Split('\n');
      var golden = recorded.Split('\n');
      var hunks = 0;
      for (var a = 0; a < owned.Length && a < golden.Length; ++a) {
        if (owned[a] == golden[a])
          continue;

        details.Add($"  at {a + 1}:");
        for (var b = Math.Max(0, a - 3); b < Math.Min(owned.Length, a + 4); ++b)
          details.Add((b == a ? "> " : "  ") + b + " O " + owned[b]);
        for (var b = Math.Max(0, a - 3); b < Math.Min(golden.Length, a + 4); ++b)
          details.Add((b == a ? "> " : "  ") + b + " G " + golden[b]);
        if (++hunks >= 3)
          break;
      }
    }

    File.WriteAllLines("/home/hawky/tmp/js1679/parity-diff.txt", details);
    TestContext.Progress.WriteLine($"fixtures mismatches={mismatches}");
  }

  [Test]
  public static void AllProbesAgainstGolden() {
    var path = Path.Combine(Trees, "..", "probes.golden");
    var lines = File.ReadAllLines(path);
    var report = new List<string>();
    var mismatches = 0;
    var index = 0;
    while (index < lines.Length) {
      var source = ReadSection(lines, index + 1, out var after);
      var recorded = ReadSection(lines, after + 1, out after);
      index = after;
      string outcome;
      try {
        outcome = OwnedOutcome(source);
      } catch (Exception exception) {
        outcome = "CRASH: " + exception.GetType().Name + " " + exception.Message.Split('\n')[0];
      }

      if (outcome == recorded) {
        continue;
      }

      ++mismatches;
      report.Add("FAIL " + source.Split('\n')[0]);
      var owned = outcome.Split('\n');
      var golden = recorded.Split('\n');
      for (var line = 0; line < Math.Max(owned.Length, golden.Length); ++line) {
        var a = line < owned.Length ? owned[line] : "<ends>";
        var b = line < golden.Length ? golden[line] : "<ends>";
        if (a != b) {
          report.Add("     line " + (line + 1));
          report.Add("     owned : " + a);
          report.Add("     golden: " + b);
          break;
        }
      }
    }

    File.WriteAllLines("/home/hawky/tmp/js1679/probes.txt", report);
    TestContext.Progress.WriteLine($"probe mismatches={mismatches}");
  }

  private static string ReadSection(string[] lines, int from, out int next) {
    var text = new StringBuilder();
    var index = from;
    for (; index < lines.Length && !lines[index].StartsWith("@@@", StringComparison.Ordinal); ++index)
      text.Append(lines[index]).Append('\n');

    next = index;
    return text.ToString();
  }

  [Test]
  public static void DumpForOf() {
    var text = string.Join("\n---\n", new[] {
      "a?.b;",
      "a?.b = c;",
      "(a, b) => ({ c: a });",
      "class A { [c](){ } }",
    }.Select(OwnedOutcome));
    File.WriteAllText("/home/hawky/tmp/js1679/forof.txt", text);
  }

  private static string OwnedOutcome(string source) {
    try {
      return OwnedTreeText(JsParser.ParseFile(new JsSource(source)));
    } catch (SyntaxErrorException asScript) {
      try {
        return OwnedTreeText(JsParser.ParseFile(new JsSource(source), module: true));
      } catch (SyntaxErrorException asModule) {
        var deeper = asModule.Error.Position.Offset > asScript.Error.Position.Offset ? asModule : asScript;
        return $"error: {deeper.Error.Message} at {deeper.Error.Position.Line}:{deeper.Error.Position.Column}\n";
      }
    }
  }

  private static string OwnedTreeText(Program program) {
    var text = new StringBuilder();
    WriteNode(program, text, 0);
    return text.ToString();
  }

  private static void WriteNode(Node node, StringBuilder text, int depth) {
    text.Append(node.Type).Append('@').Append(node.Range.Start).Append(':').Append(node.Range.End);
    var lines = new List<string>();
    foreach (var (name, value) in ScalarProperties(node)) {
      var line = new StringBuilder();
      Write(value, line);
      lines.Add($"{name}: {line}");
    }

    var children = node.ChildNodes.ToList();
    if (lines.Count == 0 && children.Count == 0) {
      text.Append(Newline);
      return;
    }

    text.Append(Newline);
    foreach (var line in lines)
      text.Append(' ', (depth + 1) * 2).Append(line).Append(Newline);

    if (children.Count == 0)
      return;

    text.Append(' ', (depth + 1) * 2).Append("Children: [").Append(Newline);
    foreach (var child in children)
      WriteNode(child, text, depth + 1);

    text.Append(' ', (depth + 1) * 2).Append("]").Append(Newline);
  }

  private static IEnumerable<(string Name, object? Value)> ScalarProperties(Node node) {
    var properties = node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
      .Where(p => p.GetIndexParameters().Length == 0 && !_skipped.Contains(p.Name))
      .OrderBy(p => p.Name, StringComparer.Ordinal);
    foreach (var property in properties) {
      object? value;
      try {
        value = property.GetValue(node);
      } catch (TargetInvocationException) {
        continue;
      }

      if (value is null || value is Node || IsDefault(value))
        continue;

      // The oracle hides every enumerable property behind the children - a non-empty string hides
      // among its characters too - and only the empty string ever reaches a line of its own.
      if (value is not string { Length: 0 } && value is IEnumerable)
        continue;

      yield return (property.Name, value);
    }
  }

  private static bool IsDefault(object value) {
    if (!value.GetType().IsValueType)
      return false;

    return value.Equals(Activator.CreateInstance(value.GetType()));
  }

  private static void Write(object? value, StringBuilder text) {
    switch (value) {
      case null:
        text.Append("null");
        return;
      case string s:
        text.Append(Quote(s));
        return;
      case IEnumerable list:
        text.Append('[');
        var first = true;
        foreach (var item in list) {
          if (!first)
            text.Append(", ");

          Write(item, text);
          first = false;
        }

        text.Append(']');
        return;
      default:
        text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        return;
    }
  }

  private static string Quote(string value) {
    var text = new StringBuilder("\"");
    foreach (var ch in value) {
      text.Append(ch switch {
        '"' => "\\\"",
        '\\' => "\\\\",
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        _ => ch.ToString()
      });
    }

    return text.Append('"').ToString();
  }

}
