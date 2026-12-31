using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Patterns in the canonical form of <see cref="RegexRuntime"/> with subjects and starts (#4557), and a function
/// that gives the spans of the first match, which the interpreter finds with .NET's <c>Regex</c>.
/// </summary>
internal static class GoRegexCases {

  /// <summary>The module of <c>Spans(subject, pattern, start)</c>.</summary>
  public static IrModule Module { get; } = Make();

  private static IrModule Make() {
    IrLocal subject = new("subject", IrType.String), pattern = new("pattern", IrType.String), start = new("start", IrType.I32);
    var spans = IrType.Array(IrType.I32);
    return new("M", [new("Spans", true, spans, [subject, pattern, start], [], new IrBlock([
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.RegexExec, spans, [new IrLocalRef(subject), new IrLocalRef(pattern), new IrLocalRef(start)]))
    ]))]);
  }

  /// <summary>The calls.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [.. Cases()];

  private static IEnumerable<PrototypeCall> Cases() {
    (string Pattern, string Subject, int Start)[] rows = [
      // Row 1: groups, choices, sets, repetitions that take most or least.
      ("(a)(c)?b", "xxab", 0), ("ab", "abab", 1), ("(a|ab)(c|bcd)(d*)", "abcd", 0), (@"\u0061[\u0062-\u0063]+", "xabcbd", 0), (@"[^\u0061\u0063]", "acab", 0),
      ("a+", "baaa", 0), ("a+?", "baaa", 0), ("a*?b", "aab", 0), ("(?:ab)*", "ababa", 0), ("(?:ab)+?c", "xababc", 0), ("(?:ab)??c", "abc", 0), ("(?:ab)?c", "abc", 0),
      ("a*ab", "aaab", 0), ("(a+)(a+)b", "aaaab", 0), ("(a+?)(a+)b", "aaaab", 0), (@"\-\.", "a-.", 0), ("d", "abc", 0), ("b(c)d|b(c)", "abce", 0),
      // Row 2: the start, the bounds of a repetition, empty texts.
      ("", "abc", -1), ("", "abc", 0), ("", "abc", 3), ("", "abc", 4), ("", "", 0), ("a", "", 0), ("a", "abc", 1), ("(a){0}b", "ab", 0), ("(?:a|b){1}", "ba", 0), ("a{2}", "aaa", 0),
      ("(?:ab){2,}", "ab ababab", 0), ("a{0,2}", "aaa", 0), ("(?:a|b){1,2}?c", "abac", 0), ("(?:c?){1}d", "ccd", 0), ("a{2,3}?", "aaaa", 0), ("a{10}", "aaaaaaaaaaaa", 0), ("(?:a{2}){2}", "aaaaa", 0),
      // Row 3: looks, backreferences, the anchor.
      ("a(?=b)", "acab", 0), ("a(?!b)", "abac", 0), ("(?<=a)b", "cbab", 0), ("(?<=a)b", "ab", 1), ("(?<!a)b", "abcb", 0), ("(?=(a+))a*b", "baaabac", 0), ("(?=(a+))a*b\\1", "baaabac", 0),
      ("(?!(a)b)a", "abac", 0), ("(.)?(?!)|b", "ab", 0), (@"(?<=([\u0061-\u0062]+)c)d", "abcd", 0), ("(?<=(a)(b)|c)d", "abd", 0), (@"(?<=\1(a))b", "aab", 0), (@"(?<=\1(a))b", "ab", 0), (@"(?<=\1\1(a))b", "aab", 0),
      (@"(a)b\1c", "abac", 0), (@"(a)b\1c", "abbc", 0), (@"(ab)\1", "aba", 0), (@"(a)?b\1c", "bc", 0), (@"\1(a)|x", "x", 0), (@"\2(a)(b)", "ab", 0), ("^b", "ab", 1), ("^b", "ab", 0), ("^a", "ab", 0), ("x|^b", "abx", 1),
      ("(?:(?=(a))a)*b", "aab", 0), ("(?:(?!(b))[^c])+", "aabc", 0), ("(?<!(?:ab|c))d", "abdcdd", 0),
      // Row 4: empty iterations, the last capture of a group in a repetition.
      ("(a*)*", "b", 0), ("(a*)+", "b", 0), ("(a*)*", "aab", 0), ("(?:a|(b?))*c", "abac", 0), ("(?:){2,3}a", "a", 0), ("(?:()|a)+b", "ab", 0), ("(?:(a)|b)+", "ab", 0), ("((a)|b)+", "ab", 0),
      ("(?:(a)|b)?b", "ab", 0), ("(?:(a)|b){0,1}b", "ab", 0), ("(?:(?:(a)|b)c)+", "acbc", 0), ("(z)((a+)?(b+)?(c))*", "zaacbbbcac", 0), ("(?:(a)|(b)|(c))*(?:d|e)", "abcabe", 0), (@"(?:(a)|b\1)+", "abaab", 0),
      ("(?:(a)x|a)*b", "axab", 0), ("(?:(a)|(?:(b)c)|b)*d", "abbcbd", 0),
      // Row 5: code units.
      (@"[\uD800-\uDBFF][\uDC00-\uDFFF]", "a\U0001F600", 0), (@"\uDE00", "\U0001F600", 0), (@"[\u0000-\uFFFF]", "\U0001F600", 1), (@"\u20AC(?![\u0000-\uFFFF])", "\u20AC\u20AC", 0), (@"\u00e9|\u00C9", "x\u00E9", 0)
    ];
    foreach (var (pattern, subject, start) in rows)
      yield return new("Spans", [subject, pattern, start]);
  }

}
