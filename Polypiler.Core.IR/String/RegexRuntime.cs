using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Polypiler.Core.IR;

/// <summary>
/// The regular expressions of the IR whose pattern a program makes when it runs (#1895):
/// <see cref="IrIntrinsicOp.RegexExec"/>. Its pattern is in a canonical form that .NET's
/// <see cref="Regex"/> without options and ECMAScript's <c>RegExp</c> with the flag <c>d</c> read the
/// same way, which a frontend writes: every character a <c>\uHHHH</c> escape or a class of such escapes,
/// no shorthand class, no flag; groups <c>( )</c>, <c>(?: )</c>, <c>(?= )</c>, <c>(?! )</c>, <c>(?&lt;= )</c> and
/// <c>(?&lt;! )</c>; the quantifiers <c>* + ? {n} {n,} {n,m}</c>, greedy and lazy; <c>|</c>; <c>^</c> for the
/// start of the subject; <c>(?!)</c> for no match. A backreference <c>\1</c>…<c>\9</c> to a group that
/// took part in no match matches the empty string, as in ECMAScript: .NET is given
/// <c>(?(1)\1|)</c> in its place.
/// </summary>
public static class RegexRuntime {

  private static readonly ConcurrentDictionary<string, Regex> _compiled = new();

  /// <summary>Whether the operation is defined on the types, or <see langword="null"/> for an operation that is not <see cref="IrIntrinsicOp.RegexExec"/>.</summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments)
    => op == IrIntrinsicOp.RegexExec
      ? result == IrType.Array(IrType.I32) && arguments.Count == 3 && arguments[0].IsString && arguments[1].IsString && arguments[2] == IrType.I32
      : null;

  /// <summary>
  /// The pattern as .NET reads it. Each backreference is written as a test of its group. Each group
  /// that repeats begins every repetition by forgetting the groups inside it, as ECMAScript's
  /// <c>RepeatMatcher</c> does (§22.2.2.3.1), where .NET would keep a group of an earlier repetition:
  /// <c>(?:(?&lt;-N&gt;)|)</c> takes the capture of group N back where it has one, in front of the content,
  /// which is put into a group of its own.
  /// </summary>
  /// <param name="pattern">The canonical pattern.</param>
  /// <returns>The .NET pattern.</returns>
  public static string ToDotNet(string pattern) {
    var written = new StringBuilder();
    var open = new Stack<(int Content, int First)>();
    var groups = 0;
    var inClass = false;
    for (var index = 0; index < pattern.Length; ++index) {
      var unit = pattern[index];
      if (unit == '\\' && index + 1 < pattern.Length) {
        var next = pattern[++index];
        if (!inClass && next is >= '1' and <= '9')
          written.Append("(?(").Append(next).Append(")\\").Append(next).Append("|)");
        else
          written.Append(unit).Append(next);
        continue;
      }

      written.Append(unit);
      if (inClass) {
        inClass = unit != ']';
        continue;
      }

      switch (unit) {
        case '[':
          inClass = true;
          break;
        case '(':
          var prefix = Prefix(pattern, index);
          written.Append(pattern, index + 1, prefix);
          index += prefix;
          if (prefix == 0)
            ++groups;
          open.Push((written.Length, groups + 1));
          break;
        case ')' when open.Count > 0:
          var (content, first) = open.Pop();
          if (first <= groups && Repeats(pattern, index + 1)) {
            var forget = new StringBuilder();
            for (var group = first; group <= groups; ++group)
              forget.Append("(?:(?<-").Append(group).Append(">)|)");
            // The content may be an alternation: it goes into a group of its own behind what forgets.
            written.Insert(written.Length - 1, ')');
            written.Insert(content, forget.Append("(?:").ToString());
          }

          break;
      }
    }

    return written.ToString();
  }

  /// <summary>The length of what follows the parenthesis of a group before its content: 0 for a group that captures.</summary>
  private static int Prefix(string pattern, int index) {
    if (index + 1 >= pattern.Length || pattern[index + 1] != '?')
      return 0;
    return index + 2 < pattern.Length && pattern[index + 2] == '<' ? 3 : 2;
  }

  /// <summary>Whether a quantifier at the position lets what it follows match more than once.</summary>
  private static bool Repeats(string pattern, int index) {
    if (index >= pattern.Length)
      return false;
    if (pattern[index] is '*' or '+')
      return true;
    if (pattern[index] != '{')
      return false;

    var close = pattern.IndexOf('}', index);
    if (close < 0)
      return false;
    var bounds = pattern.Substring(index + 1, close - index - 1).Split(',');
    var most = bounds.Length == 1 ? bounds[0] : bounds[1];
    return most.Length == 0 || !int.TryParse(most, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) || count > 1;
  }

  /// <summary>The first match of the canonical pattern in the subject from a start on.</summary>
  /// <param name="subject">The subject.</param>
  /// <param name="pattern">The canonical pattern.</param>
  /// <param name="start">Where the search begins.</param>
  /// <returns>Start and length of the match and of each group, -1 and 0 for a group without a match; empty where nothing matches.</returns>
  public static int[] Exec(string subject, string pattern, int start) {
    if (start < 0 || start > subject.Length)
      return [];
    var match = _compiled.GetOrAdd(pattern, key => new Regex(ToDotNet(key), RegexOptions.CultureInvariant)).Match(subject, start);
    if (!match.Success)
      return [];
    var result = new int[match.Groups.Count * 2];
    for (var group = 0; group < match.Groups.Count; ++group) {
      result[group * 2] = match.Groups[group].Success ? match.Groups[group].Index : -1;
      result[group * 2 + 1] = match.Groups[group].Success ? match.Groups[group].Length : 0;
    }

    return result;
  }

}
