using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Polypiler.Core.Frontends.X86.Asm.Syntax;

namespace Polypiler.Tests.Frontends.X86Asm;

/// <summary>
/// The text of a parsed assembler file: one line of the file per text line, every node as its type
/// and its properties in name order, a position as <c>line:column</c>. A property that is
/// <see langword="null"/> or an empty list prints nowhere. The recorded trees of the fixtures
/// (<c>tests/fixtures/x86-asm/golden/trees</c>) and the probes hold this text.
/// </summary>
internal static class AsmTreeText {

  public static string Of(AsmListing listing) {
    var text = new StringBuilder("AsmListing\n");
    foreach (var line in listing.Lines) {
      text.Append("  ");
      Write(text, line);
      text.Append('\n');
    }

    return text.ToString();
  }

  /// <summary>The text of one node, an operand or a statement, on one line.</summary>
  public static string Node(object node) {
    var text = new StringBuilder();
    Write(text, node);
    return text.ToString();
  }

  private static void Write(StringBuilder text, object? value) {
    switch (value) {
      case string s:
        text.Append('"').Append(s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"');
        return;
      case bool b:
        text.Append(b ? "true" : "false");
        return;
      case AsmPosition at:
        text.Append(at.ToString());
        return;
      case int or ulong:
        text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        return;
      case IEnumerable items:
        text.Append('[');
        var first = true;
        foreach (var item in items) {
          if (!first)
            text.Append(", ");
          Write(text, item);
          first = false;
        }
        text.Append(']');
        return;
    }

    var type = value!.GetType();
    text.Append(type.Name).Append('(');
    var separator = "";
    foreach (var property in Members(type)) {
      var member = property.GetValue(value);
      if (member is null || (member is IEnumerable list and not string && !list.Cast<object>().Any()))
        continue;
      text.Append(separator).Append(property.Name).Append(": ");
      Write(text, member);
      separator = ", ";
    }

    text.Append(')');
  }

  private static IEnumerable<PropertyInfo> Members(Type type)
    => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
      .Where(property => property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract")
      .OrderBy(property => property.Name, StringComparer.Ordinal);

}
