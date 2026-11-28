using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Polypiler.Tests.Frontends.VisualBasic;

/// <summary>
/// The text of a syntax tree of the classic Visual Basic parser, every node with every property and
/// line, one node or list per line: what the recorded trees of the fixtures (<c>golden/trees/*.tree.golden</c>)
/// hold. Records print as their type and properties in name order, doubles with every bit.
/// </summary>
internal static class VbaTreeText {

  public static string Of(object tree) {
    var text = new StringBuilder();
    Write(text, tree, 0);
    return text.Append('\n').ToString();
  }

  /// <summary>The shape of a tree on one line: the type of every node, the names, operators and kinds it carries, its children in order.</summary>
  public static string Shape(object? value) {
    switch (value) {
      case null:
        return "_";
      case string text:
        return text;
      case Enum member:
        return member.ToString();
      case IEnumerable items:
        return "[" + string.Join(" ", items.Cast<object?>().Select(Shape)) + "]";
    }

    var type = value.GetType();
    var parts = new StringBuilder(type.Name.StartsWith("Vba", StringComparison.Ordinal) ? type.Name[3..] : type.Name);
    var children = new List<string>();
    foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0).OrderBy(property => property.MetadataToken)) {
      var child = property.GetValue(value);
      if (child is string text && property.Name is "Name" or "Operator" or "Construct" or "Kind" or "Label" or "Target" or "Variable" or "Is" or "Text" or "Suffix")
        children.Add(property.Name + "=" + text);
      else if (child is not (null or string or bool or int or long or double))
        children.Add(Shape(child));
      else if (child is bool flag && flag && property.Name is not "IsArray")
        children.Add(property.Name);
    }

    if (children.Count > 0)
      parts.Append('(').Append(string.Join(" ", children)).Append(')');
    return parts.ToString();
  }

  private static void Write(StringBuilder text, object? value, int depth) {
    switch (value) {
      case null:
        text.Append("null");
        return;
      case string s:
        text.Append('"').Append(s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"');
        return;
      case double d:
        text.Append(d.ToString("R", CultureInfo.InvariantCulture));
        return;
      case bool b:
        text.Append(b ? "true" : "false");
        return;
      case int or long:
        text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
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
    foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0).OrderBy(property => property.Name, StringComparer.Ordinal)) {
      if (!first)
        text.Append(", ");
      first = false;
      text.Append(property.Name).Append(": ");
      Write(text, property.GetValue(value), depth);
    }

    text.Append(')');
  }

}
