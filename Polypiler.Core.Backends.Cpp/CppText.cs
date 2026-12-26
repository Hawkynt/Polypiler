using System;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The parentheses of an expression by the place it stands in (#3431). An operator is written in a pair, which
/// it needs beside another one; a place with an end of its own - a condition, an argument, what is assigned or
/// returned - needs none. What a text is, is read from the text: a pair around all of it, or a name or a call,
/// which binds tighter than any operator. Whatever is neither keeps the parentheses it has or is given a pair.
/// </summary>
internal static class CppText {

  private const string IsNull = " == nullptr";
  private const string IsNotNull = " != nullptr";

  /// <summary>An expression in a place with an end of its own: without the pair around all of it.</summary>
  /// <param name="text">The expression.</param>
  /// <returns>The text, with its pair where that holds a comma operator.</returns>
  public static string Alone(string text) => IsWrapped(text) && !text.StartsWith("(static_cast<void>(", StringComparison.Ordinal) ? text[1..^1] : text;

  /// <summary>An expression as a condition: an assignment keeps its pair, which tells the compiler that it is no <c>==</c>.</summary>
  /// <param name="text">The expression.</param>
  public static string Condition(string text) => IsWrapped(text) && Assigns(text) ? text : Alone(text);

  /// <summary>An expression in front of something that binds as tight as a call does.</summary>
  /// <param name="text">The expression.</param>
  public static string Operand(string text) => IsWrapped(text) || IsPrimary(text) ? text : $"({text})";

  /// <summary>A side of a comparison: compilers take a <c>!</c> there for one meant for the whole.</summary>
  /// <param name="text">The expression.</param>
  public static string Compared(string text) => text[0] == '!' ? $"({text})" : text;

  /// <summary>A member of an object: <c>p-&gt;m</c> for what a pointer points to.</summary>
  /// <param name="text">The object.</param>
  /// <param name="member">The member, with its arguments where it is called.</param>
  public static string Member(string text, string member) {
    var inner = Alone(text);
    if (inner[0] == '*' && inner[1..] is var pointer && (IsWrapped(pointer) || IsPrimary(pointer)))
      return $"{pointer}->{member}";

    return $"{Operand(text)}.{member}";
  }

  /// <summary>The negation of a truth value; that of a test for <c>null</c> is the other test.</summary>
  /// <param name="text">The truth value.</param>
  public static string Not(string text) {
    if (text[0] == '!')
      return text[1..];
    if (!IsWrapped(text))
      return "!" + Operand(text);

    return Turned(text, IsNull, IsNotNull) ?? Turned(text, IsNotNull, IsNull) ?? "!" + text;
  }

  /// <summary>A test of one value for <c>null</c> as the other one, or nothing where the text is no such test.</summary>
  private static string? Turned(string text, string test, string other)
    => text.EndsWith(test + ")", StringComparison.Ordinal) && text[1..^(test.Length + 1)] is var value && (IsWrapped(value) || IsPrimary(value))
      ? $"({value}{other})"
      : null;

  /// <summary>Whether one pair of parentheses stands around all of a text.</summary>
  /// <param name="text">The text.</param>
  public static bool IsWrapped(string text) {
    if (text[0] != '(')
      return false;

    var depth = 0;
    for (var at = 0; at < text.Length; at = Next(text, at)) {
      depth += text[at] switch { '(' => 1, ')' => -1, _ => 0 };
      if (depth == 0)
        return at == text.Length - 1;
    }

    return false;
  }

  /// <summary>
  /// Whether a text is a name, a call, an element or a member: it begins with a name, and no space stands in it
  /// but between brackets. An operator has spaces around it, one in front of its operand is no part of a name.
  /// </summary>
  private static bool IsPrimary(string text) {
    if (!char.IsAsciiLetter(text[0]) && text[0] is not ('_' or ':'))
      return false;

    var (brackets, angles) = (0, 0);
    for (var at = 0; at < text.Length; at = Next(text, at))
      switch (text[at]) {
        case '(' or '[' or '{':
          ++brackets;
          break;
        case ')' or ']' or '}':
          --brackets;
          break;
        case '<' when brackets == 0:
          ++angles;
          break;
        case '>' when brackets == 0 && text[at - 1] != '-':
          --angles;
          break;
        case ' ' when brackets == 0 && angles == 0:
          return false;
      }

    return true;
  }

  /// <summary>Whether the outermost operator of a text in a pair of parentheses is an assignment.</summary>
  private static bool Assigns(string text) {
    var depth = 0;
    for (var at = 0; at < text.Length; at = Next(text, at)) {
      depth += text[at] switch { '(' or '[' or '{' => 1, ')' or ']' or '}' => -1, _ => 0 };
      if (depth == 1 && string.CompareOrdinal(text, at, " = ", 0, 3) == 0)
        return true;
    }

    return false;
  }

  /// <summary>The place after a character, or after the string or the character literal that begins there.</summary>
  private static int Next(string text, int at) {
    if (text[at] is not ('"' or '\'') || (text[at] == '\'' && at > 0 && char.IsAsciiLetterOrDigit(text[at - 1])))
      return at + 1;

    var quote = text[at++];
    while (text[at] != quote)
      at += text[at] == '\\' ? 2 : 1;
    return at + 1;
  }

}
