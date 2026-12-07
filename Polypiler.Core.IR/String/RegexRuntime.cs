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
/// <c>(?(1)\1|)</c> in its place. A group inside a repetition keeps its capture of an earlier
/// repetition where a later one has none, as .NET and Microsoft's VBScript keep it; ECMAScript forgets
/// it, so node refuses such a match where it runs (see the helper <c>$regexExec</c>).
/// </summary>
public static class RegexRuntime {

  private static readonly ConcurrentDictionary<string, Regex> _compiled = new();

  /// <summary>Whether the operation is defined on the types, or <see langword="null"/> for an operation that is not <see cref="IrIntrinsicOp.RegexExec"/>.</summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments)
    => op == IrIntrinsicOp.RegexExec
      ? result == IrType.Array(IrType.I32) && arguments.Count == 3 && arguments[0].IsString && arguments[1].IsString && arguments[2] == IrType.I32
      : null;

  /// <summary>
  /// The pattern as .NET reads it: each backreference written as a test of its group, so that one to a
  /// group without a match matches the empty string, as in ECMAScript. A group inside a repetition keeps
  /// its capture of an earlier repetition where a later one has none, as .NET does and as Microsoft's
  /// VBScript does (JScript 5.5's engine), where ECMAScript's <c>RepeatMatcher</c> would forget it.
  /// </summary>
  /// <param name="pattern">The canonical pattern.</param>
  /// <returns>The .NET pattern.</returns>
  public static string ToDotNet(string pattern) {
    var written = new StringBuilder();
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
      if (inClass)
        inClass = unit != ']';
      else if (unit == '[')
        inClass = true;
    }

    return written.ToString();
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
