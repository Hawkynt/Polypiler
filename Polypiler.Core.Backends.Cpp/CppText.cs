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

  /// <summary>The comparisons, each beside the opposite one.</summary>
  private static readonly string[] Comparisons = [" == ", " != ", " < ", " >= ", " > ", " <= "];

  /// <summary>An expression in a place with an end of its own: without the pair around all of it.</summary>
  /// <param name="text">The expression.</param>
  /// <returns>The text, with its pair where that holds a comma operator.</returns>
  public static string Alone(string text) => IsWrapped(text) && !text.StartsWith("(static_cast<void>(", StringComparison.Ordinal) ? text[1..^1] : text;

  /// <summary>An expression as a condition: an assignment keeps its pair, which tells the compiler that it is no <c>==</c>.</summary>
  /// <param name="text">The expression.</param>
  public static string Condition(string text) => IsWrapped(text) && Assigns(text) ? text : Alone(text);

  /// <summary>An expression in front of something that binds as tight as a call does.</summary>
  /// <param name="text">The expression.</param>
  public static string Operand(string text) => IsPrimary(text) ? text : $"({text})";

  /// <summary>A side of a comparison: compilers take a <c>!</c> there for one meant for the whole.</summary>
  /// <param name="text">The expression.</param>
  public static string Compared(string text) => text[0] == '!' ? $"({text})" : text;

  /// <summary>A member of an object: <c>p-&gt;m</c> for what a pointer points to.</summary>
  /// <param name="text">The object.</param>
  /// <param name="member">The member, with its arguments where it is called.</param>
  public static string Member(string text, string member) {
    var inner = Alone(text);
    if (inner[0] == '*' && inner[1..] is var pointer && IsPrimary(pointer))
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

  /// <summary>
  /// A comparison as the one that is true where it is false (#4879): <c>(a &gt;= b)</c> for <c>(a &lt; b)</c>. Each operator
  /// of a text stands in a pair of its own, so a pair with one operator at its outermost level is that operator of two values.
  /// </summary>
  /// <param name="text">The comparison, whose sides are ordered: a NaN is neither below nor above.</param>
  /// <returns>The other comparison, or <see langword="null"/> where the text is no single one.</returns>
  public static string? Opposite(string text) {
    if (!IsWrapped(text))
      return null;

    string? turned = null;
    var (brackets, angles) = (0, 0);
    for (var at = 1; at < text.Length - 1; at = Next(text, at))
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
          // A second space begins another operator, or ends what is none.
          if (turned is not null || Array.FindIndex(Comparisons, comparison => string.CompareOrdinal(text, at, comparison, 0, comparison.Length) == 0) is not (>= 0 and var found))
            return null;

          var behind = at + Comparisons[found].Length;
          turned = text[..at] + Comparisons[found ^ 1] + text[behind..];
          at = behind - 1;
          break;
      }

    return turned;
  }

  /// <summary>A test of one value for <c>null</c> as the other one, or nothing where the text is no such test.</summary>
  private static string? Turned(string text, string test, string other)
    => text.EndsWith(test + ")", StringComparison.Ordinal) && text[1..^(test.Length + 1)] is var value && IsPrimary(value)
      ? $"({value}{other})"
      : null;

  /// <summary>What a value of a type is made of, where a text is that and nothing else: <c>x</c> of <c>T(x)</c> and of <c>T{x}</c> (#3595).</summary>
  /// <param name="text">The text.</param>
  /// <param name="type">The type.</param>
  /// <param name="open">The bracket behind the type, <c>(</c> or <c>{</c>.</param>
  /// <returns>What stands in the brackets, or <see langword="null"/> for any other text.</returns>
  public static string? Within(string text, string type, char open)
    => text.StartsWith(type, StringComparison.Ordinal) && IsWrapped(text[type.Length..], open) ? text[(type.Length + 1)..^1] : null;

  /// <summary>Whether one pair of parentheses stands around all of a text.</summary>
  /// <param name="text">The text.</param>
  /// <param name="open">The bracket the pair begins with.</param>
  public static bool IsWrapped(string text, char open = '(') {
    if (text.Length == 0 || text[0] != open)
      return false;

    var close = open == '(' ? ')' : '}';
    var depth = 0;
    for (var at = 0; at < text.Length; at = Next(text, at)) {
      depth += text[at] == open ? 1 : text[at] == close ? -1 : 0;
      if (depth == 0)
        return at == text.Length - 1;
    }

    return false;
  }

  /// <summary>
  /// Whether a text binds as tight as a call does: a name, a pair of parentheses, or a call, an element or a member
  /// of one. No space stands in it but between brackets; an operator has spaces around it or begins the text.
  /// </summary>
  private static bool IsPrimary(string text) {
    if (!char.IsAsciiLetter(text[0]) && text[0] is not ('_' or ':' or '('))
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
