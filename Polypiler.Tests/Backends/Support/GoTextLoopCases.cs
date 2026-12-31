using System.Collections.Generic;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Loops over the code units of a string and loops that append to one (#4245, #4246, #4247), in JavaScript: with units
/// of several bytes, surrogate pairs, an index outside the string, and strings written or read while the loop runs. Half
/// of a surrogate pair as a text is not among them: Go has no string for it, and the package panics.
/// </summary>
internal static class GoTextLoopCases {

  /// <summary>The JavaScript source.</summary>
  public const string Script = """
    /** @param {string} s @returns {number} */
    export function sum(s) { let t = 0; for (let i = 0; i < s.length; i++) t = (t * 31 + s.charCodeAt(i)) | 0; return t; }

    /** @param {string} s @returns {number} */
    export function every(s) { let t = 0; let i = 0; while (i < s.length) { t = (t * 7 + s.charCodeAt(i)) | 0; i += 2; } return t; }

    /** @param {string} s @returns {number} */
    export function next(s) { let t = 0; for (let i = 0; i < s.length; i++) { const c = s.charCodeAt(i + 1); if (c > 60) t = (t * 3 + c) | 0; } return t; }

    /** @param {string} s @returns {number} */
    export function pairs(s) { let t = 0; let i = 0; while (i + 1 < s.length) { const a = s.charAt(i++); const b = s.charAt(i++); if (a === b) t++; } return t; }

    /** @param {string} s @returns {number} */
    export function twice(s) { const n = s.length; let t = 0; for (let i = 0; i < n; i++) t = (t + s.charCodeAt(i)) | 0; s += "\u00E9"; for (let i = 0; i < s.length; i++) t = (t ^ (s.charCodeAt(i) << (i & 7))) | 0; return (t * 100 + n) | 0; }

    /** @param {string} s @returns {number} */
    export function growing(s) { let t = 0; for (let i = 0; i < s.length && s.length < 12; i++) { t = (t * 5 + s.charCodeAt(i)) | 0; s += "z"; } return t; }

    /** @param {string} s @returns {number} */
    export function spaces(s) { let i = 0; while (i < s.length && s.charCodeAt(i) === 32) i++; return i; }

    /** @param {string} s @param {number} n @returns {number} */
    export function first(s, n) { let t = 0; for (let i = -1; i < n; i++) { const c = s.charCodeAt(i); if (c > 0) t = (t * 3 + c) | 0; } return t; }

    /** @param {string} s @returns {string} */
    export function hex(s) { const digits = "0123456789abcdef"; let r = ""; for (let i = 0; i < s.length; i++) { const c = s.charCodeAt(i); r += digits.charAt((c >> 4) & 15) + digits.charAt(c & 15); } return r; }

    /** @param {string} s @returns {string} */
    export function lines(s) { let r = "<\n"; if (s.length > 0) { for (let i = 0; i < s.length; i += 4) r = r + s.substring(i, i + 4) + "\n"; } else { r += "\n"; } r += ">"; return r; }

    /** @param {number} n @returns {string} */
    export function until(n) { let r = ""; for (let i = 0; i < n; i++) { r += "ab"; if (r.length > 9) break; } return r; }

    /** @param {number} n @returns {string} */
    export function both(n) { let r = ""; let q = "."; for (let i = 0; i < n; i++) { r += "a"; for (let k = 0; k < 3; k++) q += k; } return r + q + r; }

    /** @param {number} n @returns {string} */
    export function made(n) { let r = ""; for (let i = 0; i < n; i++) r += String.fromCharCode(65 + (i * 47)); let t = 0; for (let k = 0; k < r.length; k++) t = (t * 7 + r.charCodeAt(k)) | 0; return r + t; }
    """;

  /// <summary>Calls of <see cref="Script"/> with the value node gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> Calls { get; } = [
    (new("sum", [""]), "0"), (new("sum", ["a"]), "97"), (new("sum", ["ab"]), "3105"), (new("sum", ["aabbc"]), "92568579"), (new("sum", ["  x"]), "31864"),
    (new("sum", ["\u00E9\u20AC"]), "15587"), (new("sum", ["a\uD83D\uDE00b"]), "57849694"), (new("sum", ["Hello, World"]), "-505841268"), (new("every", [""]), "0"),
    (new("every", ["a"]), "97"), (new("every", ["ab"]), "97"), (new("every", ["aabbc"]), "5538"), (new("every", ["  x"]), "344"), (new("every", ["\u00E9\u20AC"]), "233"),
    (new("every", ["a\uD83D\uDE00b"]), "57511"), (new("every", ["Hello, World"]), "1509938"), (new("next", [""]), "0"), (new("next", ["a"]), "0"), (new("next", ["ab"]), "98"),
    (new("next", ["aabbc"]), "3894"), (new("next", ["  x"]), "120"), (new("next", ["\u00E9\u20AC"]), "8364"), (new("next", ["a\uD83D\uDE00b"]), "668807"),
    (new("next", ["Hello, World"]), "1016056"), (new("pairs", [""]), "0"), (new("pairs", ["a"]), "0"), (new("pairs", ["ab"]), "0"), (new("pairs", ["aabbc"]), "2"),
    (new("pairs", ["  x"]), "1"), (new("pairs", ["\u00E9\u20AC"]), "0"), (new("pairs", ["Hello, World"]), "1"),
    (new("twice", [""]), "23300"), (new("twice", ["a"]), "46601"), (new("twice", ["ab"]), "96202"), (new("twice", ["aabbc"]), "633805"), (new("twice", ["  x"]), "164803"),
    (new("twice", ["\u00E9\u20AC"]), "2547202"), (new("twice", ["a\uD83D\uDE00b"]), "22594704"), (new("twice", ["Hello, World"]), "1084912"), (new("growing", [""]), "0"),
    (new("growing", ["a"]), "1245117157"), (new("growing", ["ab"]), "239648407"), (new("growing", ["aabbc"]), "1895457"), (new("growing", ["  x"]), "17351532"),
    (new("growing", ["\u00E9\u20AC"]), "-560787639"), (new("growing", ["a\uD83D\uDE00b"]), "1050211532"), (new("growing", ["Hello, World"]), "0"), (new("spaces", [""]), "0"),
    (new("spaces", ["a"]), "0"), (new("spaces", ["ab"]), "0"), (new("spaces", ["aabbc"]), "0"), (new("spaces", ["  x"]), "2"), (new("spaces", ["\u00E9\u20AC"]), "0"),
    (new("spaces", ["a\uD83D\uDE00b"]), "0"), (new("spaces", ["Hello, World"]), "0"), (new("hex", [""]), ""), (new("hex", ["a"]), "61"), (new("hex", ["ab"]), "6162"),
    (new("hex", ["aabbc"]), "6161626263"), (new("hex", ["  x"]), "202078"), (new("hex", ["\u00E9\u20AC"]), "e9ac"), (new("hex", ["a\uD83D\uDE00b"]), "613d0062"),
    (new("hex", ["Hello, World"]), "48656c6c6f2c20576f726c64"), (new("lines", [""]), "<\u000A\u000A>"), (new("lines", ["a"]), "<\u000Aa\u000A>"),
    (new("lines", ["ab"]), "<\u000Aab\u000A>"), (new("lines", ["aabbc"]), "<\u000Aaabb\u000Ac\u000A>"), (new("lines", ["  x"]), "<\u000A  x\u000A>"),
    (new("lines", ["\u00E9\u20AC"]), "<\u000A\u00E9\u20AC\u000A>"), (new("lines", ["a\uD83D\uDE00b"]), "<\u000Aa\uD83D\uDE00b\u000A>"),
    (new("lines", ["Hello, World"]), "<\u000AHell\u000Ao, W\u000Aorld\u000A>"), (new("first", ["", 0.0]), "0"), (new("first", ["", 1.0]), "0"), (new("first", ["", 2.0]), "0"),
    (new("first", ["", 5.0]), "0"), (new("first", ["ab", 0.0]), "0"), (new("first", ["ab", 1.0]), "97"), (new("first", ["ab", 2.0]), "389"), (new("first", ["ab", 5.0]), "389"),
    (new("first", ["a\uD83D\uDE00", 0.0]), "0"), (new("first", ["a\uD83D\uDE00", 1.0]), "97"), (new("first", ["a\uD83D\uDE00", 2.0]), "55648"),
    (new("first", ["a\uD83D\uDE00", 5.0]), "223776"), (new("until", [0.0]), ""), (new("until", [1.0]), "ab"), (new("until", [2.0]), "abab"), (new("until", [7.0]), "ababababab"),
    (new("both", [0.0]), "."), (new("both", [1.0]), "a.012a"), (new("both", [2.0]), "aa.012012aa"), (new("both", [7.0]), "aaaaaaa.012012012012012012012aaaaaaa"),
    (new("made", [0.0]), "0"), (new("made", [1.0]), "A65"), (new("made", [2.0]), "Ap567"), (new("made", [7.0]), "Ap\u009F\u00CE\u00FD\u012C\u015B9996830")
  ];

}
