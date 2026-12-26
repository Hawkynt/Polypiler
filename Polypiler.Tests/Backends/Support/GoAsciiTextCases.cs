using System.Collections.Generic;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Texts cut, indexed and measured behind the test of a pattern (#3478), in JavaScript: patterns only ASCII passes, one
/// that lets more through, and a variable written behind its test.
/// </summary>
internal static class GoAsciiTextCases {

  /// <summary>The JavaScript source.</summary>
  public const string Script = """
    /** @param {string} hex @returns {string} */
    export function bytes(hex) {
      if (!/^[0-9A-Fa-f]*$/.test(hex)) throw new Error("no hex");
      if (hex.length % 2 !== 0) throw new Error("odd");
      let out = "";
      for (let i = 0; i < hex.length; i += 2) out += parseInt(hex.substr(i, 2), 16) + " ";
      return out;
    }

    /** @param {string} hex @returns {string} */
    export function words(hex) {
      if (!/^[0-9a-f]+$/i.test(hex)) return "no hex";
      let out = hex.length + ":";
      for (let i = 0; i < hex.length; i += 8) out += parseInt(hex.substr(i, 8), 16) + " ";
      return out;
    }

    /** @param {string} s @param {number} a @param {number} b @returns {string} */
    export function between(s, a, b) { return /^[ -~]*$/.test(s) ? s.substring(a, b) : "other"; }

    /** @param {string} s @param {number} a @param {number} n @returns {string} */
    export function part(s, a, n) { if (/^[ -~]*$/.test(s)) { return s.substr(a, n); } return "other"; }

    /** @param {string} s @param {number} a @returns {string} */
    export function rest(s, a) { if (s === "" || !/^[ -~]*$/.test(s)) { return "other"; } return s.slice(a); }

    /** @param {string} s @returns {number} */
    export function sum(s) {
      if (!/^\w*$/.test(s)) return -1;
      let sum = 0;
      for (let i = 0; i < s.length; i++) sum = (sum * 31 + s.charCodeAt(i)) | 0;
      return sum;
    }

    /** @param {number} n @returns {string} */
    export function digit(n) { return "0123456789abcdef".substr(n & 15, 1); }

    /** @param {string} s @param {string} t @returns {string} */
    export function replaced(s, t) { if (!/^[a-z]*$/.test(s)) { return "other"; } s = s.length + t; return s.length + s.substr(2, 2); }

    /** @param {string} s @param {number} a @returns {string} */
    export function open(s, a) { return /^[a-z]/.test(s) ? s.length + s.substr(a, 1) : "other"; }
    """;

  /// <summary>Calls of <see cref="Script"/> with the value node gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> Calls { get; } = [
    (new("bytes", [""]), ""), (new("bytes", ["00"]), "0 "), (new("bytes", ["DeadBeef7f"]), "222 173 190 239 127 "), (new("bytes", ["00112233445566778899aabbccddeeff"]), "0 17 34 51 68 85 102 119 136 153 170 187 204 221 238 255 "),
    (new("bytes", ["fF"]), "255 "), (new("words", [""]), "no hex"), (new("words", ["0"]), "1:0 "), (new("words", ["12345678"]), "8:305419896 "),
    (new("words", ["123456789"]), "9:305419896 9 "), (new("words", ["FFFFFFFF0"]), "9:4294967295 0 "), (new("words", ["0g"]), "no hex"), (new("words", ["00\u000A"]), "no hex"),
    (new("words", ["\u0660"]), "no hex"), (new("between", ["abcdef", 0.0, 0.0]), ""), (new("between", ["abcdef", 0.0, 6.0]), "abcdef"), (new("between", ["abcdef", 2.0, 4.0]), "cd"),
    (new("between", ["abcdef", 4.0, 2.0]), "cd"), (new("between", ["abcdef", -1.0, 99.0]), "abcdef"), (new("between", ["abcdef", 6.0, 6.0]), ""), (new("between", ["", 0.0, 1.0]), ""),
    (new("between", ["a\u00E9", 0.0, 1.0]), "other"), (new("between", ["a\u007F", 0.0, 1.0]), "other"), (new("part", ["abcdef", 2.0, 2.0]), "cd"), (new("part", ["abcdef", -2.0, 5.0]), "ef"),
    (new("part", ["abcdef", 6.0, 1.0]), ""), (new("part", ["abcdef", 5.0, 1.0]), "f"), (new("part", ["abcdef", 5.0, 2.0]), "f"), (new("part", ["abcdef", 1.0, 0.0]), ""),
    (new("part", ["abcdef", 1.0, -1.0]), ""), (new("part", ["abcdef", 0.0, 3.0]), "abc"), (new("part", ["\uD83D\uDE00", 0.0, 2.0]), "other"), (new("rest", ["abc", 0.0]), "abc"),
    (new("rest", ["abc", -1.0]), "c"), (new("rest", ["abc", 3.0]), ""), (new("rest", ["abc", 4.0]), ""), (new("rest", ["", 0.0]), "other"),
    (new("rest", ["\u20AC", 0.0]), "other"), (new("sum", [""]), "0"), (new("sum", ["a"]), "97"), (new("sum", ["Az_09"]), "63756207"),
    (new("sum", ["a b"]), "-1"), (new("digit", [0.0]), "0"), (new("digit", [9.0]), "9"), (new("digit", [15.0]), "f"),
    (new("digit", [16.0]), "0"), (new("digit", [-1.0]), "f"), (new("replaced", ["abc", "\u00E9\u00E8\u00EA"]), "4\u00E8\u00EA"), (new("replaced", ["", "\u20AC\u20ACx"]), "4\u20ACx"),
    (new("replaced", ["A", ""]), "other"), (new("open", ["a\u00E9b", 1.0]), "3\u00E9"), (new("open", ["a\u00E9b", 2.0]), "3b"), (new("open", ["\u00E9", 0.0]), "other")
  ];

}
