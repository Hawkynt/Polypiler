using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;
using Polypiler.Core.Frontends.Rust.Syntax;

namespace Polypiler.Tests.Frontends.Rust;

/// <summary>
/// The text of a syntax tree of the Rust parser, every node with every property and position, one node
/// or list per line: what the recorded trees of the fixtures (<c>golden/trees/*.tree.golden</c>) hold.
/// Nodes print as their type and properties in name order, positions as <c>line:column</c>.
/// </summary>
internal static class RustTreeText {

  public static string Of(object tree) {
    var text = new StringBuilder();
    Write(text, tree, 0);
    return text.Append('\n').ToString();
  }

  /// <summary>The shape of a tree on one line: the type of every node, the names, operators and texts it carries, its children in order, and where a refusal is.</summary>
  public static string Shape(object? value) {
    switch (value) {
      case null:
        return "_";
      case string text:
        return text;
      case Enum member:
        return member.ToString();
      case BigInteger number:
        return number.ToString(CultureInfo.InvariantCulture);
      case Span span:
        return $"{span.Line}:{span.Column}";
      case Refusal refusal:
        return $"Refusal({refusal.Code} {refusal.Construct} @{refusal.At.Line}:{refusal.At.Column})";
      case IEnumerable items:
        return "[" + string.Join(" ", items.Cast<object?>().Select(Shape)) + "]";
    }

    var type = value.GetType();
    if (IsTuple(type))
      return "(" + string.Join(" ", Members(type).Select(member => Shape(Read(member, value)))) + ")";

    var parts = new StringBuilder(type.Name);
    var children = new List<string>();
    foreach (var member in Members(type)) {
      var child = Read(member, value);
      if (member.Name is "At" or "ReceiverAt" or "Text" && child is not string)
        continue;

      if (child is string text)
        children.Add(member.Name + "=" + text);
      else if (child is bool flag) {
        if (flag)
          children.Add(member.Name);
      } else if (child is int or byte) {
        children.Add(member.Name + "=" + Convert.ToString(child, CultureInfo.InvariantCulture));
      } else if (child is not null && !(child is ICollection { Count: 0 })) {
        children.Add(child is ReceiverKind or StructForm or TypeShape ? member.Name + "=" + child : Shape(child));
      }
    }

    if (children.Count > 0)
      parts.Append('(').Append(string.Join(" ", children)).Append(')');
    return parts.ToString();
  }

  private static bool IsTuple(Type type) => type.IsGenericType && type.FullName!.StartsWith("System.ValueTuple", StringComparison.Ordinal);

  private static IEnumerable<MemberInfo> Members(Type type) => IsTuple(type)
    ? type.GetFields(BindingFlags.Public | BindingFlags.Instance).OrderBy(field => field.Name, StringComparer.Ordinal)
    : type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract").OrderBy(property => property.Name, StringComparer.Ordinal);

  private static object? Read(MemberInfo member, object value) => member is PropertyInfo property ? property.GetValue(value) : ((FieldInfo)member).GetValue(value);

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
      case int or byte:
        text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        return;
      case BigInteger number:
        text.Append(number.ToString(CultureInfo.InvariantCulture));
        return;
      case Span span:
        text.Append(span.Line.ToString(CultureInfo.InvariantCulture)).Append(':').Append(span.Column.ToString(CultureInfo.InvariantCulture));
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
    text.Append(IsTuple(type) ? "" : type.Name).Append('(');
    var first = true;
    foreach (var member in Members(type)) {
      var child = Read(member, value);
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
    _ => false
  };

}
