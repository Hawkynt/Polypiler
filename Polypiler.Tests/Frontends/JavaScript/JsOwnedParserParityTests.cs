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

/// <summary>
/// The owned parser (generated from <c>js.pgram</c>) against the sealed golden trees Acornima
/// recorded (#1679): every JavaScript fixture and every probe gives the same tree - node types,
/// ranges and scalar properties - or the same syntax error at the same place.
/// </summary>
[TestFixture]
public static class JsOwnedParserParityTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string Trees = Path.Combine(Fixtures, "javascript", "golden", "trees");

  private static readonly HashSet<string> _skipped = new(StringComparer.Ordinal) {
    "Type", "TypeText", "Range", "RangeRef", "LocationRef", "ChildNodes", "UserData", "Length"
  };

  private const char Newline = '\n';

  private static IEnumerable<TestCaseData> FixtureNames()
    => Directory.EnumerateFiles(Fixtures, "*.js", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/'))
      .Order(StringComparer.Ordinal)
      .Select(name => new TestCaseData(name).SetArgDisplayNames(name));

  private static IEnumerable<TestCaseData> Probes() {
    var lines = File.ReadAllLines(Path.Combine(Trees, "..", "probes.golden"));
    var index = 0;
    while (index < lines.Length) {
      var source = ReadSection(lines, index + 1, out var after);
      var recorded = ReadSection(lines, after + 1, out after);
      index = after;
      yield return new TestCaseData(source, recorded).SetArgDisplayNames(source.Split('\n')[0]);
    }
  }

  [TestCaseSource(nameof(FixtureNames))]
  public static void Fixture_GivenItsGoldenTree_WhenParsedByTheOwnedParser_ThenTheTreesAreIdentical(string name) {
    var source = File.ReadAllText(Path.Combine(Fixtures, name));
    var recorded = File.ReadAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden")).ReplaceLineEndings("\n");

    AssertSameTree(OwnedOutcome(source), recorded);
  }

  [TestCaseSource(nameof(Probes))]
  public static void Probe_GivenItsGoldenTree_WhenParsedByTheOwnedParser_ThenTheTreesAreIdentical(string source, string recorded)
    => AssertSameTree(OwnedOutcome(source), recorded);

  /// <summary>Equal texts, or a failure naming the first line that differs.</summary>
  internal static void AssertSameTree(string owned, string golden) {
    if (owned == golden)
      return;

    var ownedLines = owned.Split('\n');
    var goldenLines = golden.Split('\n');
    for (var line = 0; line < Math.Max(ownedLines.Length, goldenLines.Length); ++line) {
      var a = line < ownedLines.Length ? ownedLines[line] : "<ends>";
      var b = line < goldenLines.Length ? goldenLines[line] : "<ends>";
      if (a != b)
        Assert.Fail($"line {line + 1}\n  owned : {a}\n  golden: {b}");
    }
  }

  private static string ReadSection(string[] lines, int from, out int next) {
    var text = new StringBuilder();
    var index = from;
    for (; index < lines.Length && !lines[index].StartsWith("@@@", StringComparison.Ordinal); ++index)
      text.Append(lines[index]).Append('\n');

    next = index;
    return text.ToString();
  }

  internal static string OwnedOutcome(string source) {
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
