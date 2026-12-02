using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Acornima.Ast;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Renders a parsed JavaScript program as text: every node with its scalar properties in name order,
/// its children in document order and every position - the reading the golden files seal for the
/// grammar migration of #1679. The renderer walks names, not types: the tree the generated parser
/// will build carries the same node, child and property names, so the same text is the parity
/// contract across the switch.
/// </summary>
internal static class JsTreeText {

  /// <summary>The properties that restate the header, aggregate the children or hold foreign objects.</summary>
  private static readonly HashSet<string> _skipped = new(StringComparer.Ordinal) {
    "Type", "TypeText", "Range", "RangeRef", "LocationRef", "ChildNodes", "UserData", "Length"
  };

  /// <summary>The newline of the golden text - the platform's own would seal CRLF on Windows.</summary>
  private const char Newline = '\n';

  /// <summary>The rendered program.</summary>
  public static string Of(Program program) {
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

    var children = Children(node);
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

  private static List<Node> Children(Node node) {
    var children = new List<Node>();
    foreach (var child in node.ChildNodes)
      children.Add(child);

    return children;
  }

  private static IEnumerable<(string Name, object? Value)> ScalarProperties(Node node) {
    var seen = new HashSet<string>(StringComparer.Ordinal);
    var properties = node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
      .Where(p => p.GetIndexParameters().Length == 0 && !_skipped.Contains(p.Name))
      .OrderBy(p => p.Name, StringComparer.Ordinal);
    foreach (var property in properties) {
      if (!seen.Add(property.Name))
        continue;

      object? value;
      try {
        value = property.GetValue(node);
      } catch (TargetInvocationException) {
        continue;
      }

      if (value is null || value is Node || IsDefault(value))
        continue;

      if (value is IEnumerable items) {
        var anyItem = false;
        foreach (var item in items) {
          anyItem = true;
          if (item is Node)
            break;
        }

        if (anyItem)
          continue;
      }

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
