using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Strings made of the code units of others and tests of regular expressions (#2994), in JavaScript: the
/// characters around every length of UTF-8, and patterns with everything Go's <c>regexp</c> writes otherwise.
/// </summary>
internal static class GoStringCases {

  /// <summary>The JavaScript source: substrings, repeats, code units, the order, and one function per pattern.</summary>
  public const string Script = """
    /** @param {string} s @param {number} a @param {number} b @returns {string} */
    export function between(s, a, b) { return s.substring(a, b); }

    /** @param {string} s @param {number} a @param {number} n @returns {string} */
    export function part(s, a, n) { return s.substr(a, n); }

    /** @param {string} s @param {number} a @returns {string} */
    export function rest(s, a) { return s.slice(a); }

    /** @param {string} s @returns {string} */
    export function thrice(s) { return s.repeat(3); }

    /** @param {number} u @returns {string} */
    export function unit(u) { return String.fromCharCode(u); }

    /** @param {string} a @param {string} b @returns {boolean} */
    export function before(a, b) { return a < b; }

    /** @param {string} a @param {string} b @returns {boolean} */
    export function notAfter(a, b) { return a <= b; }

    /** @param {string} hex @returns {string} */
    export function bytes(hex) {
      if (!/^[0-9A-Fa-f]*$/.test(hex)) return "no hex";
      let out = "";
      for (let i = 0; i < hex.length; i += 2) out += parseInt(hex.substr(i, 2), 16) + " ";
      return out;
    }

    /** @param {string} s @returns {boolean} */
    export function p1(s) { return /^[0-9A-Fa-f]*$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p2(s) { return /^[0-9a-f]+$/i.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p3(s) { return /[^0-9]/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p4(s) { return /(?:[^0-9]+)/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p5(s) { return /^$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p6(s) { return /^a|b$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p7(s) { return /^(?:ab|cd){2,3}$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p8(s) { return /a{0,2}?b/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p9(s) { return /^(a|b*)c?$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p10(s) { return /[]/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p11(s) { return /^a[]*$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p12(s) { return /^\.\*\+\?\(\)\[\]\{\}\|\^\$\\\/-$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p13(s) { return /[\-\]^\\]/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p14(s) { return /^\w+\s\d$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p15(s) { return /\u00e9|\uFFFD/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p16(s) { return /^[\0-\x1f\x7f-\ud7ff\ue000-\uffff]+$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p17(s) { return /^a{02}$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p18(s) { return /(^b)|(c$)/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p19(s) { return /^[a-c]+?d$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p20(s) { return /(?:x{10}){100}/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function p21(s) { return /^[ -~]{3}$/.test(s); }
    """;

  /// <summary>The texts every pattern is tested with.</summary>
  private static readonly string[] _subjects = [
    "", "0", "09afAF", "09af\u000A", "ab", "cd", "abcd", "ababcdab",
    "abcdabcd", "b", "aab", "aac", "bbc", "c", "aa", "a",
    "aaa", "abcabd", "x y", "word 7", "A_z9 5", ".*+?()[]{}|^$\\/-", "-", "]",
    "^", "\\", "\u00E9", "\uFFFD", "\uD83D\uDE00", "1\uD83D\uDE002", "\u0001\u007F\u3000\uFFFF", "~ !",
    "\u007F\u007F\u007F", new string('x', 999), new string('x', 1000), "K", "\u212A", "ABCDEF"
  ];

  /// <summary>The indexes of the texts of <see cref="_subjects"/> node finds a match in, for <c>p1</c>, <c>p2</c> and so on.</summary>
  private static readonly int[][] _matches = [
    [0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 37],
    [1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 37],
    [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37],
    [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37],
    [0],
    [4, 6, 7, 8, 9, 10, 11, 14, 15, 16, 17],
    [6],
    [4, 6, 7, 8, 9, 10, 12, 17],
    [0, 9, 12, 13, 15],
    [],
    [15],
    [21],
    [21, 22, 23, 24, 25],
    [19, 20],
    [26, 27],
    [26, 27, 30, 32, 36],
    [14],
    [9, 11, 12, 13],
    [5, 6, 17],
    [34],
    [10, 11, 12, 16, 18, 31]
  ];

  /// <summary>Texts in the order node gives them, that of their code units: U+FFFF behind every pair of surrogates.</summary>
  private static readonly string[] _ordered = [
    "", "a", "ab", "a\uD800\uDC00", "a\uFFFF", "b", "\u007F", "\u0080",
    "\uD7FF", "\uD800\uDC00", "\uDBFF\uDFFF", "\uE000", "\uFFFF"
  ];

  /// <summary>The first and the last character of every length of UTF-8, 13 code units.</summary>
  private const string Widths = "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz";

  /// <summary>Every call of <see cref="Script"/> with the value node gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> Calls { get; } = [
    (new("rest", [Widths, 0.0]), "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("between", [Widths, 0.0, 0.0]), ""), (new("between", [Widths, 0.0, 13.0]), "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("rest", [Widths, 1.0]), "\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"),
    (new("between", [Widths, 0.0, 1.0]), "a"), (new("between", [Widths, 1.0, 13.0]), "\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("rest", [Widths, 2.0]), "\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("between", [Widths, 0.0, 2.0]), "a\u007F"),
    (new("between", [Widths, 2.0, 13.0]), "\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("rest", [Widths, 3.0]), "\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("between", [Widths, 0.0, 3.0]), "a\u007F\u0080"), (new("between", [Widths, 3.0, 13.0]), "\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"),
    (new("rest", [Widths, 4.0]), "\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("between", [Widths, 0.0, 4.0]), "a\u007F\u0080\u07FF"), (new("between", [Widths, 4.0, 13.0]), "\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("rest", [Widths, 5.0]), "\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"),
    (new("between", [Widths, 0.0, 5.0]), "a\u007F\u0080\u07FF\u0800"), (new("between", [Widths, 5.0, 13.0]), "\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("rest", [Widths, 6.0]), "\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("between", [Widths, 0.0, 6.0]), "a\u007F\u0080\u07FF\u0800\uD7FF"),
    (new("between", [Widths, 6.0, 13.0]), "\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("rest", [Widths, 7.0]), "\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("between", [Widths, 0.0, 7.0]), "a\u007F\u0080\u07FF\u0800\uD7FF\uE000"), (new("between", [Widths, 7.0, 13.0]), "\uFFFF\uD800\uDC00\uDBFF\uDFFFz"),
    (new("rest", [Widths, 8.0]), "\uD800\uDC00\uDBFF\uDFFFz"), (new("between", [Widths, 0.0, 8.0]), "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF"), (new("between", [Widths, 8.0, 13.0]), "\uD800\uDC00\uDBFF\uDFFFz"), (new("rest", [Widths, 10.0]), "\uDBFF\uDFFFz"),
    (new("between", [Widths, 0.0, 10.0]), "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00"), (new("between", [Widths, 10.0, 13.0]), "\uDBFF\uDFFFz"), (new("rest", [Widths, 12.0]), "z"), (new("between", [Widths, 0.0, 12.0]), "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFF"),
    (new("between", [Widths, 12.0, 13.0]), "z"), (new("rest", [Widths, 13.0]), ""), (new("between", [Widths, 0.0, 13.0]), "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz"), (new("between", [Widths, 13.0, 13.0]), ""),
    (new("between", [Widths, 1.0, 8.0]), "\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF"), (new("between", [Widths, 8.0, 10.0]), "\uD800\uDC00"), (new("between", [Widths, 10.0, 8.0]), "\uD800\uDC00"), (new("between", ["", 0.0, 0.0]), ""),
    (new("between", ["abc", -1.0, 99.0]), "abc"), (new("between", ["abc", 1.0, 1.0]), ""), (new("rest", ["abc", -1.0]), "c"), (new("rest", ["", 3.0]), ""),
    (new("part", ["abcdef", 2.0, 2.0]), "cd"), (new("part", ["abcdef", -2.0, 5.0]), "ef"), (new("part", ["abcdef", 6.0, 1.0]), ""), (new("part", ["abcdef", 1.0, 0.0]), ""),
    (new("part", ["abcdef", 1.0, -1.0]), ""), (new("part", [Widths, 8.0, 2.0]), "\uD800\uDC00"), (new("thrice", [""]), ""), (new("thrice", ["a"]), "aaa"),
    (new("thrice", ["\u00E9\uD83D\uDE00"]), "\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00"), (new("unit", [9.0]), "\u0009"), (new("unit", [65.0]), "A"), (new("unit", [127.0]), "\u007F"),
    (new("unit", [128.0]), "\u0080"), (new("unit", [255.0]), "\u00FF"), (new("unit", [2047.0]), "\u07FF"), (new("unit", [2048.0]), "\u0800"),
    (new("unit", [55295.0]), "\uD7FF"), (new("unit", [57344.0]), "\uE000"), (new("unit", [65535.0]), "\uFFFF"), (new("unit", [65601.0]), "A"),
    (new("unit", [-65470.0]), "B"), (new("bytes", [""]), ""), (new("bytes", ["00"]), "0 "), (new("bytes", ["DeadBeef7f"]), "222 173 190 239 127 "),
    (new("bytes", ["abc"]), "171 12 "), (new("bytes", ["0g"]), "no hex"), (new("bytes", ["00\u000A"]), "no hex"), (new("bytes", ["\u0660\u0660"]), "no hex"),
    .. from left in Enumerable.Range(0, _ordered.Length)
       from right in Enumerable.Range(0, _ordered.Length)
       from orEqual in new[] { false, true }
       select (new PrototypeCall(orEqual ? "notAfter" : "before", [_ordered[left], _ordered[right]]), left < right || orEqual && left == right ? "true" : "false"),
    .. _matches.SelectMany((matches, pattern) => _subjects.Select((subject, index) => (new PrototypeCall($"p{pattern + 1}", [subject]), matches.Contains(index) ? "true" : "false")))
  ];

}
