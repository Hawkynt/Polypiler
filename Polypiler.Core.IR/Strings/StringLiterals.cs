using System;
using System.Collections.Generic;
using System.Globalization;

namespace Polypiler.Core.IR.Strings;

/// <summary>
/// The text of a constant string as the IR writes it between the quotes of <c>string&lt;enc&gt;("…")</c>:
/// every character is a scalar, encoded in the string's encoding; <c>\u{1F600}</c> is the scalar of one
/// to six hexadecimal digits, encoded the same way; <c>\xNN</c> (four digits, <c>\xNNNN</c>, in UTF-16)
/// is one code unit as it is, so that an ill-formed constant can be written; <c>\\</c> and <c>\"</c>
/// are the backslash and the quote.
/// </summary>
public static class StringLiterals {

  /// <summary>The code units a literal writes.</summary>
  /// <param name="encoding">The encoding of the string.</param>
  /// <param name="body">The text between the quotes.</param>
  /// <returns>The code units.</returns>
  /// <exception cref="FormatException">An escape is malformed, or a scalar is one the encoding cannot hold.</exception>
  public static ushort[] Parse(TextEncoding encoding, string body) {
    ArgumentNullException.ThrowIfNull(body);
    var units = new List<ushort>();
    void Scalar(int scalar, int at)
      => units.AddRange(Utf.Encode(encoding, scalar) ?? throw new FormatException($"U+{scalar:X4} at {at} is no scalar {TextEncodings.Name(encoding)} can encode."));

    for (var index = 0; index < body.Length;) {
      var character = body[index];
      if (character != '\\') {
        var scalar = char.IsSurrogatePair(body, index) ? char.ConvertToUtf32(body, index) : char.IsSurrogate(character) ? -1 : character;
        Scalar(scalar, index);
        index += scalar > 0xFFFF ? 2 : 1;
        continue;
      }

      var escape = index + 1 < body.Length ? body[index + 1] : '\0';
      switch (escape) {
        case '\\' or '"':
          units.Add(escape);
          index += 2;
          break;
        case 'x':
          var digits = encoding == TextEncoding.Utf16Le ? 4 : 2;
          units.Add((ushort)Hex(body, index + 2, digits, index));
          index += 2 + digits;
          break;
        case 'u' when index + 2 < body.Length && body[index + 2] == '{' && body.IndexOf('}', index + 3) is var close and > 0 && close - index - 3 is >= 1 and <= 6:
          Scalar(Hex(body, index + 3, close - index - 3, index), index);
          index = close + 1;
          break;
        default:
          throw new FormatException($"The escape at {index} is none of \\\\, \\\", \\x and \\u{{…}}.");
      }
    }

    return [.. units];
  }

  private static int Hex(string body, int start, int digits, int at)
    => start + digits <= body.Length && int.TryParse(body.AsSpan(start, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
      ? value
      : throw new FormatException($"The escape at {at} needs {digits} hexadecimal digits.");

}
