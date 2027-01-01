using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Patterns whose sets hold halves of surrogate pairs (#4689), as JavaScript functions, on texts with and
/// without characters above U+FFFF; what each pattern says of each text is recorded from node.
/// </summary>
internal static class GoPairPatternCases {

  private static readonly string[] _subjects = [
    "",
    "a",
    "ab",
    "abc",
    "a\nb",
    "\uD7FF",
    "\uE000",
    "\uFFFF",
    "\uD800\uDC00",
    "\uDBFF\uDFFF",
    "\uD83D\uDE00",
    "a\uD83D\uDE00",
    "\uD83D\uDE00b",
    "a\uD83D\uDE00b",
    "\uD83D\uDE00\uD83D\uDE00",
    "\uD835\uDC00",
    "\u00E9\uD835\uDC00",
    "\u20AC,",
    "\uD83D\uDE01,\uD83D\uDE00"
  ];

  /// <summary>The literals of the patterns, each with what node's <c>test</c> gives for the texts, 1 for a match.</summary>
  private static readonly (string Pattern, string Matches)[] _patterns = [
    (@"/^.$/", "0100011100000000000"),
    (@"/^.{2}$/", "0010000011100001010"),
    (@"/^.{3}$/", "0001000000011000100"),
    (@"/^.{4}$/", "0000000000000110000"),
    (@"/a.*b/", "0011000000000100000"),
    (@"/a.b/", "0000000000000000000"),
    (@"/^.*$/", "1111011111111111111"),
    (@"/^[^a]/", "0000011111101011111"),
    (@"/[^a]$/", "0011111111111111111"),
    (@"/^[^,]*,/", "0000000000000000011"),
    (@"/^[^,]+?,[^,]{2}$/", "0000000000000000001"),
    (@"/^\D\W\S$/", "0000100000011000100"),
    (@"/^[\ud800-\udbff]/", "0000000011101011001"),
    (@"/[\udc00-\udfff]$/", "0000000011110011101"),
    (@"/\ud83d/", "0000000000111110001"),
    (@"/\ude00/", "0000000000111110001"),
    (@"/\ud83d\ude00/", "0000000000111110001"),
    (@"/^\ude00/", "0000000000000000000"),
    (@"/\ude00\ud83d/", "0000000000000010000"),
    (@"/^[\ud7ff\ud800]/", "0000010010000000000"),
    (@"/^[\udfff\ue000]/", "0000001000000000000"),
    (@"/^[\ud7ff-\ud800]/", "0000010010000000000"),
    (@"/^[\udfff-\ue000]$/", "0000001000000000000"),
    (@"/[\udfff-\uffff]$/", "0000001101000000000"),
    (@"/[\ud7fe-\ue001]/", "0000011011111111101"),
    (@"/^[\u0061-\ude00]+$/", "0111010010111111100"),
    (@"/[^\ud83d]\ude00/", "0000000000000000000"),
    (@"/[^\udfff]$/", "0111111110111111111"),
    (@"/^A.{2}B$/i", "0000000000000100000"),
    (@"/^(?:.|(ab)){1,2}$/", "0111011111100001010"),
    (@"/^\p{L}+$/u", "0111000010000001100"),
    (@"/^[a\u{10000}-\u{10FFFF}]{2}$/u", "0000000000010010000"),
    (@"/^(?:\p{L}|\u{1F600})b?$/u", "0110000010101001000"),
    (@"/^\u{1F600}/u", "0000000000101010000"),
    (@"/[\u{1F600}-\u{1F601}],/u", "0000000000000000001"),
    (@"/^.\ud83d|\ude00.$/", "0000000000011100000")
  ];

  /// <summary>The JavaScript source: one function per pattern.</summary>
  public static string Script { get; } = string.Join("\n", _patterns.Select((entry, index) => $"/** @param {{string}} s @returns {{boolean}} */\nexport function p{index}(s) {{ return {entry.Pattern}.test(s); }}\n"));

  /// <summary>Every pattern on every text.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> Calls { get; } = [
    .. _patterns.SelectMany((entry, index) => _subjects.Select((subject, at) => (new PrototypeCall("p" + index, [subject]), entry.Matches[at] == '1' ? "true" : "false")))
  ];

}
