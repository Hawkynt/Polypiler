using System.Collections.Generic;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Searches in strings, their parts, trims, paddings and code points (#3053), in JavaScript and in C#: around
/// every length of UTF-8 a character has, at every start, and with both sets of white space.
/// </summary>
internal static class GoSearchCases {

  /// <summary>The JavaScript source.</summary>
  public const string Script = """
    /** @param {string} s @param {string} t @returns {number} */
    export function find(s, t) { return s.indexOf(t); }

    /** @param {string} s @param {string} t @param {number} i @returns {number} */
    export function findFrom(s, t, i) { return s.indexOf(t, i); }

    /** @param {string} s @param {string} t @returns {number} */
    export function findLast(s, t) { return s.lastIndexOf(t); }

    /** @param {string} s @param {string} t @param {number} i @returns {number} */
    export function findLastFrom(s, t, i) { return s.lastIndexOf(t, i | 0); }

    /** @param {string} s @param {string} t @returns {string} */
    export function has(s, t) {
      return (s.includes(t) ? "i" : "-") + (s.startsWith(t) ? "s" : "-") + (s.endsWith(t) ? "e" : "-") + (s.indexOf(t) >= 0 ? "p" : "-") + (s.indexOf(t) === -1 ? "n" : "-") + (s.indexOf(t) === 0 ? "0" : "-");
    }

    /** @param {string} s @returns {string} */
    export function first(s) { return s.replace("ab", "<$&>") + s.replace("", "^"); }

    /** @param {string} s @returns {string} */
    export function every(s) { return s.replaceAll("ab", "<b$$>"); }

    /** @param {string} s @param {string} t @param {number} n @returns {string} */
    export function parts(s, t, n) {
      const all = s.split(t), some = s.split(t, n);
      return all.length + ":" + all.join("|") + " " + some.length + ":" + some.join("|");
    }

    /** @param {string} s @param {string} t @returns {string} */
    export function rejoined(s, t) { return s.split(",").join(t); }

    /** @param {string} s @returns {string} */
    export function trimmed(s) { return "[" + s.trim() + "][" + s.trimStart() + "][" + s.trimEnd() + "]"; }

    /** @param {string} s @param {number} n @param {string} t @returns {string} */
    export function padded(s, n, t) { return s.padStart(n, t) + "|" + s.padEnd(n, t); }

    /** @param {string} s @returns {string} */
    export function points(s) {
      let r = "";
      for (const c of s) r = c + r;
      return r;
    }

    /** @param {string} s @param {number} i @returns {number} */
    export function point(s, i) { return s.codePointAt(i); }

    /** @param {Uint8Array} b @returns {string} */
    export function latin(b) { return String.fromCharCode(...b); }

    /** @param {string} s @param {number} k @returns {string} */
    export function caesar(s, k) {
      const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
      const out = [];
      for (let i = 0; i < s.length; i++) {
        const at = alphabet.indexOf(s.charAt(i));
        out.push(at < 0 ? s.charAt(i) : alphabet.charAt((at + k) % 26));
      }
      return out.join("");
    }
    """;

  /// <summary>The first and the last character of every length of UTF-8, 13 code units.</summary>
  private const string Widths = "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF\uD800\uDC00\uDBFF\uDFFFz";

  /// <summary>ECMA-262's white space.</summary>
  private const string Spaces = "\u0009\u000A\u000B\u000C\u000D \u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";

  /// <summary>Every call of <see cref="Script"/> with the value node 22 gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> ScriptCalls { get; } = [
    (new("find", ["", ""]), "0"), (new("findLast", ["", ""]), "0"), (new("has", ["", ""]), "isep-0"), (new("find", ["", "a"]), "-1"),
    (new("findLast", ["", "a"]), "-1"), (new("has", ["", "a"]), "----n-"), (new("find", ["abc", ""]), "0"), (new("findLast", ["abc", ""]), "3"),
    (new("has", ["abc", ""]), "isep-0"), (new("find", ["abcabc", "abc"]), "0"), (new("findLast", ["abcabc", "abc"]), "3"), (new("has", ["abcabc", "abc"]), "isep-0"),
    (new("find", ["abcabc", "bc"]), "1"), (new("findLast", ["abcabc", "bc"]), "4"), (new("has", ["abcabc", "bc"]), "i-ep--"), (new("find", ["aaaa", "aa"]), "0"),
    (new("findLast", ["aaaa", "aa"]), "2"), (new("has", ["aaaa", "aa"]), "isep-0"), (new("find", ["abc", "abcd"]), "-1"), (new("findLast", ["abc", "abcd"]), "-1"),
    (new("has", ["abc", "abcd"]), "----n-"), (new("find", ["abc", "x"]), "-1"), (new("findLast", ["abc", "x"]), "-1"), (new("has", ["abc", "x"]), "----n-"),
    (new("find", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00"]), "1"), (new("findLast", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00"]), "4"), (new("has", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00"]), "i--p--"), (new("find", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9"]), "0"),
    (new("findLast", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9"]), "6"), (new("has", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9"]), "isep-0"), (new("find", [Widths, "z"]), "12"), (new("findLast", [Widths, "z"]), "12"),
    (new("has", [Widths, "z"]), "i-ep--"), (new("find", [Widths, "\uFFFF"]), "7"), (new("findLast", [Widths, "\uFFFF"]), "7"), (new("has", [Widths, "\uFFFF"]), "i--p--"),
    (new("find", [Widths, "\uDBFF\uDFFF"]), "10"), (new("findLast", [Widths, "\uDBFF\uDFFF"]), "10"), (new("has", [Widths, "\uDBFF\uDFFF"]), "i--p--"), (new("find", ["\u0000a\u0000", "\u0000"]), "0"),
    (new("findLast", ["\u0000a\u0000", "\u0000"]), "2"), (new("has", ["\u0000a\u0000", "\u0000"]), "isep-0"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", -1.0]), "0"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", -1.0]), "0"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 0.0]), "0"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 0.0]), "0"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 1.0]), "3"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 1.0]), "0"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 2.0]), "3"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 2.0]), "0"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 3.0]), "3"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 3.0]), "3"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 4.0]), "6"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 4.0]), "3"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 5.0]), "6"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 5.0]), "3"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 6.0]), "6"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 6.0]), "6"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 7.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 7.0]), "6"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 8.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\u00E9", 8.0]), "6"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", -1.0]), "1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", -1.0]), "-1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 0.0]), "1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 0.0]), "-1"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 1.0]), "1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 1.0]), "1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 2.0]), "4"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 2.0]), "1"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 3.0]), "4"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 3.0]), "1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 4.0]), "4"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 4.0]), "4"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 5.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 5.0]), "4"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 6.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 6.0]), "4"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 7.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 7.0]), "4"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 8.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "\uD83D\uDE00", 8.0]), "4"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", -1.0]), "0"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", -1.0]), "0"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 0.0]), "0"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 0.0]), "0"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 1.0]), "1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 1.0]), "1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 2.0]), "2"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 2.0]), "2"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 3.0]), "3"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 3.0]), "3"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 4.0]), "4"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 4.0]), "4"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 5.0]), "5"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 5.0]), "5"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 6.0]), "6"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 6.0]), "6"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 7.0]), "7"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 7.0]), "7"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 8.0]), "7"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "", 8.0]), "7"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", -1.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", -1.0]), "-1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 0.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 0.0]), "-1"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 1.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 1.0]), "-1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 2.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 2.0]), "-1"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 3.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 3.0]), "-1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 4.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 4.0]), "-1"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 5.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 5.0]), "-1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 6.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 6.0]), "-1"), (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 7.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 7.0]), "-1"),
    (new("findFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 8.0]), "-1"), (new("findLastFrom", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00\u00E9", "x", 8.0]), "-1"), (new("findFrom", [Widths, "z", 0.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 0.0]), "-1"),
    (new("findFrom", [Widths, "z", 1.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 1.0]), "-1"), (new("findFrom", [Widths, "z", 2.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 2.0]), "-1"),
    (new("findFrom", [Widths, "z", 3.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 3.0]), "3"), (new("findFrom", [Widths, "z", 4.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 4.0]), "3"),
    (new("findFrom", [Widths, "z", 5.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 5.0]), "3"), (new("findFrom", [Widths, "z", 6.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 6.0]), "3"),
    (new("findFrom", [Widths, "z", 7.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 7.0]), "3"), (new("findFrom", [Widths, "z", 8.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 8.0]), "3"),
    (new("findFrom", [Widths, "z", 9.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 9.0]), "3"), (new("findFrom", [Widths, "z", 10.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 10.0]), "3"),
    (new("findFrom", [Widths, "z", 11.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 11.0]), "3"), (new("findFrom", [Widths, "z", 12.0]), "12"), (new("findLastFrom", [Widths, "\u07FF", 12.0]), "3"),
    (new("findFrom", [Widths, "z", 13.0]), "-1"), (new("findLastFrom", [Widths, "\u07FF", 13.0]), "3"), (new("findLastFrom", ["aaaa", "aa", 0.0]), "0"), (new("findLastFrom", ["aaaa", "aa", 1.0]), "1"),
    (new("findLastFrom", ["aaaa", "aa", 2.0]), "2"), (new("findLastFrom", ["aaaa", "aa", 3.0]), "2"), (new("findLastFrom", ["aaaa", "aa", 4.0]), "2"), (new("findLastFrom", ["aaaa", "aa", 5.0]), "2"),
    (new("first", [""]), "^"), (new("every", [""]), ""), (new("first", ["ab"]), "<ab>^ab"), (new("every", ["ab"]), "<b$>"),
    (new("first", ["xabyab"]), "x<ab>yab^xabyab"), (new("every", ["xabyab"]), "x<b$>y<b$>"), (new("first", ["aabb"]), "a<ab>b^aabb"), (new("every", ["aabb"]), "a<b$>b"),
    (new("first", ["\u00E9\uD83D\uDE00ab"]), "\u00E9\uD83D\uDE00<ab>^\u00E9\uD83D\uDE00ab"), (new("every", ["\u00E9\uD83D\uDE00ab"]), "\u00E9\uD83D\uDE00<b$>"), (new("first", ["ba"]), "ba^ba"), (new("every", ["ba"]), "ba"),
    (new("parts", ["", ",", -1.0]), "1: 1:"), (new("parts", ["", ",", 0.0]), "1: 0:"), (new("parts", ["", ",", 1.0]), "1: 1:"), (new("parts", ["", ",", 2.0]), "1: 1:"),
    (new("parts", ["", ",", 9.0]), "1: 1:"), (new("parts", ["", "", -1.0]), "0: 0:"), (new("parts", ["", "", 0.0]), "0: 0:"), (new("parts", ["", "", 1.0]), "0: 0:"),
    (new("parts", ["", "", 2.0]), "0: 0:"), (new("parts", ["", "", 9.0]), "0: 0:"), (new("parts", ["a,b,,c", ",", -1.0]), "4:a|b||c 4:a|b||c"), (new("parts", ["a,b,,c", ",", 0.0]), "4:a|b||c 0:"),
    (new("parts", ["a,b,,c", ",", 1.0]), "4:a|b||c 1:a"), (new("parts", ["a,b,,c", ",", 2.0]), "4:a|b||c 2:a|b"), (new("parts", ["a,b,,c", ",", 9.0]), "4:a|b||c 4:a|b||c"), (new("parts", [",", ",", -1.0]), "2:| 2:|"),
    (new("parts", [",", ",", 0.0]), "2:| 0:"), (new("parts", [",", ",", 1.0]), "2:| 1:"), (new("parts", [",", ",", 2.0]), "2:| 2:|"), (new("parts", [",", ",", 9.0]), "2:| 2:|"),
    (new("parts", ["abc", ",", -1.0]), "1:abc 1:abc"), (new("parts", ["abc", ",", 0.0]), "1:abc 0:"), (new("parts", ["abc", ",", 1.0]), "1:abc 1:abc"), (new("parts", ["abc", ",", 2.0]), "1:abc 1:abc"),
    (new("parts", ["abc", ",", 9.0]), "1:abc 1:abc"), (new("parts", ["a\u00E9z", "", -1.0]), "3:a|\u00E9|z 3:a|\u00E9|z"), (new("parts", ["a\u00E9z", "", 0.0]), "3:a|\u00E9|z 0:"), (new("parts", ["a\u00E9z", "", 1.0]), "3:a|\u00E9|z 1:a"),
    (new("parts", ["a\u00E9z", "", 2.0]), "3:a|\u00E9|z 2:a|\u00E9"), (new("parts", ["a\u00E9z", "", 9.0]), "3:a|\u00E9|z 3:a|\u00E9|z"), (new("parts", ["a--b---c", "--", -1.0]), "3:a|b|-c 3:a|b|-c"), (new("parts", ["a--b---c", "--", 0.0]), "3:a|b|-c 0:"),
    (new("parts", ["a--b---c", "--", 1.0]), "3:a|b|-c 1:a"), (new("parts", ["a--b---c", "--", 2.0]), "3:a|b|-c 2:a|b"), (new("parts", ["a--b---c", "--", 9.0]), "3:a|b|-c 3:a|b|-c"), (new("parts", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00", "\uD83D\uDE00", -1.0]), "3:\u00E9|\u00E9| 3:\u00E9|\u00E9|"),
    (new("parts", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00", "\uD83D\uDE00", 0.0]), "3:\u00E9|\u00E9| 0:"), (new("parts", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00", "\uD83D\uDE00", 1.0]), "3:\u00E9|\u00E9| 1:\u00E9"), (new("parts", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00", "\uD83D\uDE00", 2.0]), "3:\u00E9|\u00E9| 2:\u00E9|\u00E9"), (new("parts", ["\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00", "\uD83D\uDE00", 9.0]), "3:\u00E9|\u00E9| 3:\u00E9|\u00E9|"),
    (new("parts", ["a,b", "a,b", -1.0]), "2:| 2:|"), (new("parts", ["a,b", "a,b", 0.0]), "2:| 0:"), (new("parts", ["a,b", "a,b", 1.0]), "2:| 1:"), (new("parts", ["a,b", "a,b", 2.0]), "2:| 2:|"),
    (new("parts", ["a,b", "a,b", 9.0]), "2:| 2:|"), (new("rejoined", ["", "-"]), ""), (new("rejoined", ["a", "-"]), "a"), (new("rejoined", ["a,b,c", ""]), "abc"),
    (new("rejoined", ["a,\uD83D\uDE00,c", "\u00E9, "]), "a\u00E9, \uD83D\uDE00\u00E9, c"), (new("trimmed", [""]), "[][][]"), (new("trimmed", [" "]), "[][][]"), (new("trimmed", ["x"]), "[x][x][x]"),
    (new("trimmed", [" x y "]), "[x y][x y ][ x y]"), (new("trimmed", [Spaces]), "[][][]"), (new("trimmed", ["\u0009\u000A\u000B\u000C\u000D \u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF\u00E9\u0009\u000A\u000B\u000C\u000D \u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF"]), "[\u00E9][\u00E9\u0009\u000A\u000B\u000C\u000D \u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF][\u0009\u000A\u000B\u000C\u000D \u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF\u00E9]"), (new("trimmed", ["\u0085x\u0085"]), "[\u0085x\u0085][\u0085x\u0085][\u0085x\u0085]"),
    (new("trimmed", ["\u200Bx\u200B"]), "[\u200Bx\u200B][\u200Bx\u200B][\u200Bx\u200B]"), (new("trimmed", ["\u180Ex\u180E"]), "[\u180Ex\u180E][\u180Ex\u180E][\u180Ex\u180E]"), (new("trimmed", [" \uD83D\uDE00 "]), "[\uD83D\uDE00][\uD83D\uDE00 ][ \uD83D\uDE00]"), (new("trimmed", ["\u0000 x \u0000"]), "[\u0000 x \u0000][\u0000 x \u0000][\u0000 x \u0000]"),
    (new("padded", ["abc", -2147483648.0, "0"]), "abc|abc"), (new("padded", ["abc", 0.0, "0"]), "abc|abc"), (new("padded", ["abc", 1.0, "0"]), "abc|abc"), (new("padded", ["abc", 2.0, "0"]), "abc|abc"),
    (new("padded", ["abc", 3.0, "0"]), "abc|abc"), (new("padded", ["abc", 4.0, "0"]), "0abc|abc0"), (new("padded", ["abc", 5.0, "0"]), "00abc|abc00"), (new("padded", ["abc", 7.0, "0"]), "0000abc|abc0000"),
    (new("padded", ["abc", -2147483648.0, ""]), "abc|abc"), (new("padded", ["abc", 0.0, ""]), "abc|abc"), (new("padded", ["abc", 1.0, ""]), "abc|abc"), (new("padded", ["abc", 2.0, ""]), "abc|abc"),
    (new("padded", ["abc", 3.0, ""]), "abc|abc"), (new("padded", ["abc", 4.0, ""]), "abc|abc"), (new("padded", ["abc", 5.0, ""]), "abc|abc"), (new("padded", ["abc", 7.0, ""]), "abc|abc"),
    (new("padded", ["", -2147483648.0, "xy"]), "|"), (new("padded", ["", 0.0, "xy"]), "|"), (new("padded", ["", 1.0, "xy"]), "x|x"), (new("padded", ["", 2.0, "xy"]), "xy|xy"),
    (new("padded", ["", 3.0, "xy"]), "xyx|xyx"), (new("padded", ["", 4.0, "xy"]), "xyxy|xyxy"), (new("padded", ["", 5.0, "xy"]), "xyxyx|xyxyx"), (new("padded", ["", 7.0, "xy"]), "xyxyxyx|xyxyxyx"),
    (new("padded", ["\u00E9\uD83D\uDE00", -2147483648.0, "\u00E9-"]), "\u00E9\uD83D\uDE00|\u00E9\uD83D\uDE00"), (new("padded", ["\u00E9\uD83D\uDE00", 0.0, "\u00E9-"]), "\u00E9\uD83D\uDE00|\u00E9\uD83D\uDE00"), (new("padded", ["\u00E9\uD83D\uDE00", 1.0, "\u00E9-"]), "\u00E9\uD83D\uDE00|\u00E9\uD83D\uDE00"), (new("padded", ["\u00E9\uD83D\uDE00", 2.0, "\u00E9-"]), "\u00E9\uD83D\uDE00|\u00E9\uD83D\uDE00"),
    (new("padded", ["\u00E9\uD83D\uDE00", 3.0, "\u00E9-"]), "\u00E9\uD83D\uDE00|\u00E9\uD83D\uDE00"), (new("padded", ["\u00E9\uD83D\uDE00", 4.0, "\u00E9-"]), "\u00E9\u00E9\uD83D\uDE00|\u00E9\uD83D\uDE00\u00E9"), (new("padded", ["\u00E9\uD83D\uDE00", 5.0, "\u00E9-"]), "\u00E9-\u00E9\uD83D\uDE00|\u00E9\uD83D\uDE00\u00E9-"), (new("padded", ["\u00E9\uD83D\uDE00", 7.0, "\u00E9-"]), "\u00E9-\u00E9-\u00E9\uD83D\uDE00|\u00E9\uD83D\uDE00\u00E9-\u00E9-"),
    (new("padded", ["a", -2147483648.0, "\u00E9\uD83D\uDE00"]), "a|a"), (new("padded", ["a", 0.0, "\u00E9\uD83D\uDE00"]), "a|a"), (new("padded", ["a", 1.0, "\u00E9\uD83D\uDE00"]), "a|a"), (new("padded", ["a", 2.0, "\u00E9\uD83D\uDE00"]), "\u00E9a|a\u00E9"),
    (new("padded", ["a", 4.0, "\u00E9\uD83D\uDE00"]), "\u00E9\uD83D\uDE00a|a\u00E9\uD83D\uDE00"), (new("padded", ["a", 5.0, "\u00E9\uD83D\uDE00"]), "\u00E9\uD83D\uDE00\u00E9a|a\u00E9\uD83D\uDE00\u00E9"), (new("padded", ["a", 7.0, "\u00E9\uD83D\uDE00"]), "\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00a|a\u00E9\uD83D\uDE00\u00E9\uD83D\uDE00"), (new("points", [""]), ""),
    (new("points", ["abc"]), "cba"), (new("points", [Widths]), "z\uDBFF\uDFFF\uD800\uDC00\uFFFF\uE000\uD7FF\u0800\u07FF\u0080\u007Fa"), (new("points", ["\u00E9\uD83D\uDE00\uD83D\uDE00"]), "\uD83D\uDE00\uD83D\uDE00\u00E9"), (new("point", [Widths, 0.0]), "97"),
    (new("point", [Widths, 1.0]), "127"), (new("point", [Widths, 2.0]), "128"), (new("point", [Widths, 3.0]), "2047"), (new("point", [Widths, 4.0]), "2048"),
    (new("point", [Widths, 5.0]), "55295"), (new("point", [Widths, 6.0]), "57344"), (new("point", [Widths, 7.0]), "65535"), (new("point", [Widths, 8.0]), "65536"),
    (new("point", [Widths, 9.0]), "56320"), (new("point", [Widths, 10.0]), "1114111"), (new("point", [Widths, 11.0]), "57343"), (new("point", [Widths, 12.0]), "122"),
    (new("latin", [new byte[] { }]), " | []"), (new("latin", [new byte[] { 65 }]), "A | [65]"), (new("latin", [new byte[] { 0, 127, 128, 255, 254 }]), "\u0000\u007F\u0080\u00FF\u00FE | [0,127,128,255,254]"), (new("caesar", ["", 3.0]), ""),
    (new("caesar", ["HELLO, WORLD", 3.0]), "KHOOR, ZRUOG"), (new("caesar", ["XYZ \u00E9", 29.0]), "ABC \u00E9")
  ];

  /// <summary>The C# source: the members of <c>System.String</c> with the string and with the character as the needle.</summary>
  public const string Source = """
    using System;

    public static class S {
      public static int Find(string s, char c) => s.IndexOf(c);
      public static int FindFrom(string s, char c, int i) { try { return s.IndexOf(c, i); } catch (Exception) { return -9; } }
      public static int FindText(string s, string t, int i) { try { return s.IndexOf(t, i, StringComparison.Ordinal); } catch (Exception) { return -9; } }
      public static int FindLast(string s, char c) => s.LastIndexOf(c);
      public static bool Has(string s, char c) => s.Contains(c);
      public static bool Missing(string s, char c) => s.IndexOf(c) < 0;
      public static bool Ends(string s, char c) => s.StartsWith(c) != s.EndsWith(c);
      public static string Swap(string s, char c) => s.Replace(c, '\u00E9') + s.Replace("ab", "\u00E9").Length;
      public static string Swapped(string s, string t) { try { return s.Replace(t, "-"); } catch (Exception) { return "empty"; } }
      public static string Parts(string s, char c) { var parts = s.Split(c); return parts.Length + ":" + string.Join("|", parts); }
      public static string Trims(string s) => "[" + s.Trim() + "][" + s.TrimStart() + "][" + s.TrimEnd() + "]";
      public static string Pads(string s, int n) => s.PadLeft(n) + "|" + s.PadRight(n, '\u00E9');
      public static string Turned(string s) { var a = s.ToCharArray(); for (int i = 0, j = a.Length - 1; i < j; ++i, --j) { var c = a[i]; a[i] = a[j]; a[j] = c; } return new string(a) + a.Length; }
      public static string Range(string s, int i, int n) { try { return new string(s.ToCharArray(), i, n); } catch (Exception) { return "outside"; } }
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [.. CallsOfSource()];

  private static IEnumerable<PrototypeCall> CallsOfSource() {
    foreach (var text in new[] { "", "a", "abab", "b\u00E9ab,\u20AC,a", "\uD83D\uDE00a,\uD83D\uDE00", "a\u0000a" }) {
      foreach (var needle in new[] { 'a', ',', '\u00E9', '\u20AC', '\u0000' }) {
        foreach (var method in new[] { "Find", "FindLast", "Has", "Missing", "Ends", "Swap", "Parts" })
          yield return new(method, [text, needle]);

        for (var start = -1; start <= text.Length + 1; ++start)
          yield return new("FindFrom", [text, needle, start]);
      }

      foreach (var needle in new[] { "", "a", "ab", "\uD83D\uDE00" }) {
        yield return new("Swapped", [text, needle]);
        for (var start = -1; start <= text.Length + 1; ++start)
          yield return new("FindText", [text, needle, start]);
      }

      for (var width = 0; width <= text.Length + 2; ++width)
        yield return new("Pads", [text, width]);
    }

    foreach (var text in new[] { "", " ", " x y ", "\u0085\u3000x\u2028\u0085", "\uFEFFx\uFEFF", "\u200B x \u200B", Spaces[..^1] + "\u00E9" + Spaces[..^1] })
      yield return new("Trims", [text]);

    foreach (var text in new[] { "", "a", "a\u007F\u0080\u07FF\u0800\uD7FF\uE000\uFFFF" })
      yield return new("Turned", [text]);

    foreach (var (start, length) in new[] { (0, 0), (0, 3), (1, 1), (3, 0), (4, 0), (-1, 1), (0, 4), (2, 2), (1, -1), (int.MaxValue, 1), (1, int.MaxValue) })
      yield return new("Range", ["a\u00E9z", start, length]);
  }

}
