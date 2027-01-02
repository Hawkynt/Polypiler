using System;
using System.Collections.Generic;
using System.Text;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The value of a property: its text, or the expression in it that is not evaluated, such as a property
/// function. Such a value is refused where something the import needs depends on it, and nowhere else.
/// </summary>
/// <param name="Text">The text; empty where <paramref name="Unknown"/> is given.</param>
/// <param name="Unknown">The expression nobody evaluated, or <see langword="null"/>.</param>
internal readonly record struct ProjectValue(string Text, string? Unknown = null);

/// <summary>The text of an attribute or a property, with the properties it names put in.</summary>
internal static class ProjectText {

  /// <summary>Puts the values of the properties in the place of every <c>$(Name)</c>.</summary>
  /// <param name="text">The text as the file has it.</param>
  /// <param name="property">The value of a property by its name.</param>
  public static ProjectValue Expand(string text, Func<string, ProjectValue> property) {
    var expanded = new StringBuilder();
    for (var index = 0; index < text.Length; ++index) {
      if (text[index] is '@' or '%' && index + 1 < text.Length && text[index + 1] == '(')
        return new("", Call(text, index) ?? text[index..]);

      if (text[index] != '$' || index + 1 == text.Length || text[index + 1] != '(') {
        expanded.Append(text[index]);
        continue;
      }

      if (Call(text, index) is not { } call)
        return new("", text[index..]);

      var name = call[2..^1].Trim();
      if (!IsName(name))
        return new("", call);

      var value = property(name);
      if (value.Unknown is not null)
        return value;

      expanded.Append(value.Text);
      index += call.Length - 1;
    }

    return new(expanded.ToString());
  }

  /// <summary>The parts of a list, without the empty ones; an escape such as <c>%3B</c> is its character.</summary>
  /// <param name="list">The list, its parts joined by <c>;</c>.</param>
  public static IEnumerable<string> List(string list) {
    foreach (var item in list.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
      yield return Uri.UnescapeDataString(item);
  }

  /// <summary>Whether a text is the name of a property.</summary>
  public static bool IsName(string text) {
    if (text.Length == 0 || char.IsAsciiDigit(text[0]))
      return false;

    foreach (var character in text)
      if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-'))
        return false;

    return true;
  }

  /// <summary>The characters from an index up to the parenthesis that closes the first one after it; <see langword="null"/> where none does.</summary>
  public static string? Call(string text, int start) {
    var depth = 0;
    for (var index = start; index < text.Length; ++index)
      if (text[index] == '(')
        ++depth;
      else if (text[index] == ')' && --depth == 0)
        return text[start..(index + 1)];

    return null;
  }

}
