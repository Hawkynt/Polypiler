using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Polypiler.Core;

namespace Polypiler.Tests.Frontends.Cpp;

/// <summary>
/// The text of a syntax tree of the C++ parser, every node with every property and position, one
/// node or list per line: what the recorded trees of the fixtures (<c>golden/trees/*.tree.golden</c>)
/// hold. Nodes print as their type and properties in name order; a range prints as its
/// <c>line:column</c> pair. A property the source leaves empty prints nowhere.
/// </summary>
internal static class CppTreeText {

  public static string Of(object tree) {
    var text = new StringBuilder();
    Write(text, tree, 0);
    return text.Append('\n').ToString();
  }

  private static IEnumerable<PropertyInfo> Members(Type type)
    => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
      .Where(property => property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract")
      .OrderBy(property => property.Name, StringComparer.Ordinal);

  private static void Write(StringBuilder text, object? value, int depth) {
    switch (value) {
      case null:
        text.Append("null");
        return;
      case string s:
        text.Append('"').Append(s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)).Append('"');
        return;
      case bool b:
        text.Append(b ? "true" : "false");
        return;
      case SourceRange range:
        text.Append(range.StartLine).Append(':').Append(range.StartColumn)
          .Append('-').Append(range.EndLine).Append(':').Append(range.EndColumn);
        return;
      case int or long or uint or ulong or byte or sbyte or short or ushort:
        text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        return;
      case char c:
        text.Append(c);
        return;
      case double number:
        text.Append(number.ToString("G17", CultureInfo.InvariantCulture));
        return;
      case Enum member:
        text.Append(member);
        return;
      case IEnumerable items: {
        var list = items.Cast<object?>().ToList();
        if (list.Count == 0) {
          text.Append("[]");
          return;
        }

        text.Append('[');
        foreach (var item in list) {
          text.Append('\n').Append(' ', 2 * (depth + 1));
          Write(text, item, depth + 1);
        }

        text.Append(']');
        return;
      }
    }

    var type = value.GetType();
    text.Append(type.Name).Append('(');
    var first = true;
    foreach (var member in Members(type)) {
      var child = member.GetValue(value);
      if (IsDefault(child))
        continue;

      if (!first)
        text.Append(", ");
      first = false;
      text.Append(member.Name).Append(": ");
      Write(text, child, depth);
    }

    text.Append(')');
  }

  /// <summary>Whether a property has the value a node has where the source says nothing: it is left out of the text.</summary>
  private static bool IsDefault(object? value) => value switch {
    null or false => true,
    Enum member => Convert.ToInt32(member, CultureInfo.InvariantCulture) == 0,
    ICollection { Count: 0 } => true,
    _ => false,
  };

}
