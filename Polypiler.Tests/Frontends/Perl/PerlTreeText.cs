using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// The text of a syntax tree of the Perl parser, every node with every property and line, one node
/// or list per line: what the recorded trees of the fixtures (<c>golden/trees/*.tree.golden</c>) hold.
/// Nodes print as their type and properties in name order. A lexical prints with its declarator, its
/// pad name, the unit and pad slot it was resolved to, and the package it was declared in; a unit
/// prints as its name alone, so the text stays finite where the tree and its pads point at each other.
/// </summary>
internal static class PerlTreeText {

  public static string Of(object tree) {
    var text = new StringBuilder();
    Write(text, tree, 0);
    return text.Append('\n').ToString();
  }

  /// <summary>The shape of a tree on one line: the type of every node, the names, operators and texts it carries, its children in order.</summary>
  public static string Shape(object? value) {
    switch (value) {
      case null:
        return "_";
      case string text:
        return text;
      case PerlLexical lexical:
        return LexicalText(lexical);
      case PerlUnit unit:
        return UnitText(unit);
      case Enum member:
        return member.ToString();
      case char c:
        return c.ToString();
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
      if (child is string name)
        children.Add(member.Name + "=" + name);
      else if (child is bool flag) {
        if (flag)
          children.Add(member.Name);
      } else if (child is not null && !(child is ICollection { Count: 0 }))
        children.Add(Shape(child));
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

  private static string UnitText(PerlUnit unit) => "Unit(" + (unit.Name.Length == 0 ? "-" : unit.Name) + ")";

  /// <summary>A lexical with the slot of the pad it resolves to: the pair that tells two <c>my $x</c> of the same unit apart.</summary>
  private static string LexicalText(PerlLexical lexical) {
    var slot = lexical.Unit.Pad.IndexOf(lexical);
    return $"Lexical({lexical.Kind} {lexical.PadName} {UnitText(lexical.Unit)} slot:{slot.ToString(CultureInfo.InvariantCulture)} {lexical.Package})";
  }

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
      case int or long or byte:
        text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        return;
      case char c:
        text.Append(c);
        return;
      case double number:
        text.Append(number.ToString("G17", CultureInfo.InvariantCulture));
        return;
      case PerlLexical lexical:
        text.Append(LexicalText(lexical));
        return;
      case PerlUnit unit:
        text.Append(UnitText(unit));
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
    _ => false,
  };

}
