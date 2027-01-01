using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Polypiler.Core.Frontends.Java.Syntax;

/// <summary>
/// Cuts Java source into tokens (JLS chapter 3, Java SE 21): Unicode escapes translated first (§3.3),
/// line terminators, white space and comments dropped, then identifiers, keywords, literals,
/// separators and operators. A <c>&gt;</c> is a token of its own, never <c>&gt;&gt;</c> or
/// <c>&gt;&gt;&gt;</c>, which the grammar joins from tokens that touch, so that the end of nested type
/// arguments needs no splitting (§3.2). A lexical error ends the tokens with an <see cref="JavaTokenKind.Error"/>
/// token at the place javac reports it.
/// </summary>
public static class JavaLexer {

  /// <summary>The reserved keywords and the literals <c>true</c>, <c>false</c> and <c>null</c> (§3.9, §3.10.3, §3.10.8).</summary>
  public static IReadOnlySet<string> Keywords { get; } = new HashSet<string>(StringComparer.Ordinal) {
    "abstract", "assert", "boolean", "break", "byte", "case", "catch", "char", "class", "const", "continue", "default", "do", "double",
    "else", "enum", "extends", "final", "finally", "float", "for", "goto", "if", "implements", "import", "instanceof", "int", "interface",
    "long", "native", "new", "package", "private", "protected", "public", "return", "short", "static", "strictfp", "super", "switch",
    "synchronized", "this", "throw", "throws", "transient", "try", "void", "volatile", "while", "true", "false", "null"
  };

  /// <summary>The operators and separators, longest first (§3.11, §3.12); <c>&gt;&gt;</c> and <c>&gt;&gt;&gt;</c> are joined by the grammar.</summary>
  private static readonly string[] _symbols = [
    ">>>=", "<<=", ">>=", "...", "->", "::", "++", "--", "&&", "||", "==", "!=", "<=", ">=", "+=", "-=", "*=", "/=", "&=", "|=", "^=", "%=", "<<",
    "(", ")", "{", "}", "[", "]", ";", ",", ".", "@", "=", ">", "<", "!", "~", "?", ":", "+", "-", "*", "/", "&", "|", "^", "%"
  ];

  /// <summary>Cuts a source into tokens, the last of them the end.</summary>
  /// <param name="text">The source.</param>
  /// <returns>The tokens; a lexical error is the token before the end.</returns>
  public static List<JavaToken> Tokens(string text) => new Scanner(text).Run();

  private sealed class Scanner {

    private readonly string _raw;

    /// <summary>The source after its Unicode escapes are translated.</summary>
    private readonly char[] _chars;

    /// <summary>Per translated character, and one past the last, the index in the raw source it starts at.</summary>
    private readonly int[] _rawIndex;

    private readonly int _length;

    /// <summary>A malformed Unicode escape: where javac reports it; the translated text ends before it.</summary>
    private readonly int? _escapeError;

    private readonly int[] _lineOfRaw;

    private readonly int[] _columnOfRaw;

    private readonly List<JavaToken> _tokens = [];

    private int _index;

    private bool _glued;

    public Scanner(string raw) {
      this._raw = raw;
      (this._chars, this._rawIndex, this._length, this._escapeError) = Translate(raw);
      (this._lineOfRaw, this._columnOfRaw) = Positions(raw);
    }

    /// <summary>
    /// The Unicode escapes translated (§3.3): a backslash that an even number of backslashes precedes,
    /// one or more <c>u</c> and four hexadecimal digits are the character they name. A malformed one ends
    /// the translation, at the first character that is no hexadecimal digit.
    /// </summary>
    private static (char[] Chars, int[] RawIndex, int Length, int? Error) Translate(string raw) {
      var chars = new char[raw.Length];
      var rawIndex = new int[raw.Length + 1];
      var length = 0;
      var backslashes = 0;
      for (var at = 0; at < raw.Length;) {
        var character = raw[at];
        if (character == '\\' && backslashes % 2 == 0 && at + 1 < raw.Length && raw[at + 1] == 'u') {
          var digits = at + 1;
          while (digits < raw.Length && raw[digits] == 'u')
            ++digits;

          var value = 0;
          for (var count = 0; count < 4; ++count) {
            if (digits + count >= raw.Length || !Uri.IsHexDigit(raw[digits + count])) {
              rawIndex[length] = at;
              return (chars, rawIndex, length, digits + count);
            }

            value = value * 16 + Convert.ToInt32(raw[digits + count].ToString(), 16);
          }

          rawIndex[length] = at;
          chars[length++] = (char)value;
          at = digits + 4;
          backslashes = 0;
          continue;
        }

        backslashes = character == '\\' ? backslashes + 1 : 0;
        rawIndex[length] = at;
        chars[length++] = character;
        ++at;
      }

      rawIndex[length] = raw.Length;
      return (chars, rawIndex, length, null);
    }

    /// <summary>Per raw index, and one past the end, its line and column: a line ends at CR, LF or CR LF; a tab advances the column to the next multiple of 8 plus 1.</summary>
    private static (int[] Lines, int[] Columns) Positions(string raw) {
      var lines = new int[raw.Length + 1];
      var columns = new int[raw.Length + 1];
      var line = 1;
      var column = 1;
      for (var at = 0; at <= raw.Length; ++at) {
        lines[at] = line;
        columns[at] = column;
        if (at == raw.Length)
          break;

        switch (raw[at]) {
          case '\r' when at + 1 < raw.Length && raw[at + 1] == '\n':
            ++column;
            break;
          case '\r' or '\n':
            ++line;
            column = 1;
            break;
          case '\t':
            column = (column - 1) / 8 * 8 + 9;
            break;
          default:
            ++column;
            break;
        }
      }

      return (lines, columns);
    }

    private JavaPosition At(int index) {
      var raw = this._rawIndex[index];
      return new(this._lineOfRaw[raw], this._columnOfRaw[raw]);
    }

    private JavaPosition AtRaw(int raw) => new(this._lineOfRaw[raw], this._columnOfRaw[raw]);

    private char Char(int index) => index < this._length ? this._chars[index] : '\0';

    private bool Has(int index) => index < this._length;

    private static bool IsLineEnd(char character) => character is '\n' or '\r';

    public List<JavaToken> Run() {
      try {
        while (this.Next()) {
        }

        if (this._escapeError is { } error)
          this.Error("illegal unicode escape", this.At(this._length), this.AtRaw(error));
      } catch (LexicalError error) {
        this._tokens.Add(error.Token);
      }

      var end = this.At(this._length);
      this._tokens.Add(new JavaToken(JavaTokenKind.End, "", end, end, false));
      return this._tokens;
    }

    /// <summary>Reads the next token; false at the end.</summary>
    private bool Next() {
      this._glued = true;
      while (this.Has(this._index)) {
        var character = this.Char(this._index);
        if (character is ' ' or '\t' or '\f' or '\n' or '\r' || character == '\u001a' && this._index == this._length - 1) {
          ++this._index;
          this._glued = false;
        } else if (character == '/' && this.Char(this._index + 1) == '/') {
          while (this.Has(this._index) && !IsLineEnd(this.Char(this._index)))
            ++this._index;

          this._glued = false;
        } else if (character == '/' && this.Char(this._index + 1) == '*') {
          var start = this._index;
          this._index += 2;
          while (this.Has(this._index) && !(this.Char(this._index) == '*' && this.Char(this._index + 1) == '/'))
            ++this._index;

          if (!this.Has(this._index))
            this.Error("unclosed comment", this.At(start), this.At(start));

          this._index += 2;
          this._glued = false;
        } else
          break;
      }

      if (!this.Has(this._index))
        return false;

      var first = this.Char(this._index);
      if (IsIdentifierStart(this._chars, this._index, this._length))
        this.Identifier();
      else if (char.IsAsciiDigit(first) || first == '.' && char.IsAsciiDigit(this.Char(this._index + 1)))
        this.Number();
      else if (first == '\'')
        this.CharacterLiteral();
      else if (first == '"' && this.Char(this._index + 1) == '"' && this.Char(this._index + 2) == '"')
        this.TextBlock();
      else if (first == '"')
        this.StringLiteral();
      else
        this.Symbol();

      return true;
    }

    private void Add(JavaTokenKind kind, int start, string? value = null) {
      var text = new string(this._chars, start, this._index - start);
      this._tokens.Add(new JavaToken(kind, text, this.At(start), this.At(this._index), this._glued) { Value = value });
    }

    private void Error(string message, JavaPosition start, JavaPosition at) => throw Failure(message, start, at, this._glued);

    private static LexicalError Failure(string message, JavaPosition start, JavaPosition at, bool glued)
      => new(new JavaToken(JavaTokenKind.Error, message, start, start, glued) { ErrorAt = at });

    private static bool IsIdentifierStart(char[] chars, int index, int length) {
      var character = chars[index];
      if (character < 0x80)
        return char.IsAsciiLetter(character) || character is '$' or '_';

      return CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
        or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber
        or UnicodeCategory.CurrencySymbol or UnicodeCategory.ConnectorPunctuation
        || char.IsHighSurrogate(character) && index + 1 < length && char.IsLowSurrogate(chars[index + 1]);
    }

    private static bool IsIdentifierPart(char[] chars, int index, int length) {
      if (IsIdentifierStart(chars, index, length) || char.IsLowSurrogate(chars[index]))
        return true;

      var character = chars[index];
      return character < 0x80 ? char.IsAsciiDigit(character) || character is (>= '\0' and <= '\u0008') or (>= '\u000e' and <= '\u001b') or '\u007f'
        : character is >= '\u0080' and <= '\u009f' || CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.DecimalDigitNumber
          or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.Format;
    }

    private void Identifier() {
      var start = this._index;
      while (this.Has(this._index) && IsIdentifierPart(this._chars, this._index, this._length))
        ++this._index;

      var text = new string(this._chars, start, this._index - start);
      this.Add(Keywords.Contains(text) ? JavaTokenKind.Keyword : JavaTokenKind.Identifier, start);
    }

    private void Symbol() {
      var start = this._index;
      foreach (var symbol in _symbols) {
        if (string.CompareOrdinal(new string(this._chars, start, Math.Min(symbol.Length, this._length - start)), symbol) != 0)
          continue;

        this._index += symbol.Length;
        this.Add(JavaTokenKind.Symbol, start);
        return;
      }

      this.Error("illegal character: '" + this.Char(start) + "'", this.At(start), this.At(start));
    }

    // -------------------------------------------------------------------------------------------
    // Numbers (§3.10.1, §3.10.2)

    private static bool IsDigit(char character, int radix) => radix switch {
      16 => Uri.IsHexDigit(character),
      2 => character is '0' or '1',
      8 => character is >= '0' and <= '7',
      _ => char.IsAsciiDigit(character)
    };

    /// <summary>
    /// Reads digits of a radix with underscores between them; an underscore that starts or ends the
    /// run is an error at that underscore. The count of digits read.
    /// </summary>
    private int Digits(int radix) {
      var count = 0;
      var lastUnderscore = -1;
      var start = this._index;
      while (this.Has(this._index) && (IsDigit(this.Char(this._index), radix) || this.Char(this._index) == '_')) {
        if (this.Char(this._index) == '_') {
          if (this._index == start)
            this.Error("illegal underscore", this.At(start), this.At(this._index));

          lastUnderscore = this._index;
        } else
          ++count;

        ++this._index;
      }

      if (lastUnderscore == this._index - 1)
        this.Error("illegal underscore", this.At(start), this.At(lastUnderscore));

      return count;
    }

    private void Number() {
      var start = this._index;
      var first = this.Char(start);
      var second = this.Char(start + 1);
      if (first == '0' && second is 'x' or 'X') {
        this._index += 2;
        this.HexNumber(start);
        return;
      }

      if (first == '0' && second is 'b' or 'B') {
        this._index += 2;
        if (this.Digits(2) == 0)
          this.Error("binary numbers must contain at least one binary digit", this.At(start), this.At(start));

        this.IntegerSuffix(start);
        return;
      }

      this.Digits(10);
      var isFloat = false;
      if (this.Char(this._index) == '.' && this.Char(this._index + 1) != '.') {
        ++this._index;
        isFloat = true;
        this.Digits(10);
      }

      if (this.Char(this._index) is 'e' or 'E') {
        isFloat = true;
        this.Exponent(start);
      }

      if (this.Char(this._index) is 'f' or 'F' or 'd' or 'D') {
        ++this._index;
        isFloat = true;
      }

      if (isFloat) {
        this.Add(JavaTokenKind.Float, start);
        return;
      }

      // A leading zero is an octal literal of the octal digits after it; a digit 8 or 9 starts the next token, as javac reads it.
      if (first == '0' && this._index > start + 1) {
        this._index = start + 1;
        while (this.Has(this._index) && (IsDigit(this.Char(this._index), 8) || this.Char(this._index) == '_'))
          ++this._index;

        if (this.Char(this._index - 1) == '_')
          this.Error("illegal underscore", this.At(start), this.At(this._index - 1));
      }

      this.IntegerSuffix(start);
    }

    private void Exponent(int start) {
      ++this._index;
      if (this.Char(this._index) is '+' or '-')
        ++this._index;

      if (!char.IsAsciiDigit(this.Char(this._index)) && this.Char(this._index) != '_')
        this.Error("malformed floating-point literal", this.At(start), this.At(start));

      this.Digits(10);
    }

    private void HexNumber(int start) {
      var digits = this.Digits(16);
      var isFloat = false;
      if (this.Char(this._index) == '.') {
        ++this._index;
        isFloat = true;
        digits += this.Digits(16);
      }

      if (digits == 0)
        this.Error("hexadecimal numbers must contain at least one hexadecimal digit", this.At(start), this.At(start));

      if (this.Char(this._index) is 'p' or 'P') {
        this.Exponent(start);
        if (this.Char(this._index) is 'f' or 'F' or 'd' or 'D')
          ++this._index;

        this.Add(JavaTokenKind.Float, start);
        return;
      }

      if (isFloat)
        this.Error("malformed floating-point literal", this.At(start), this.At(start));

      this.IntegerSuffix(start);
    }

    private void IntegerSuffix(int start) {
      if (this.Char(this._index) is 'l' or 'L')
        ++this._index;

      this.Add(JavaTokenKind.Integer, start);
    }

    // -------------------------------------------------------------------------------------------
    // Characters, strings and text blocks (§3.10.4 to §3.10.7)

    /// <summary>Reads an escape sequence at a backslash (§3.10.7) into a builder; a line terminator after it only in a text block, where it joins the lines.</summary>
    private void Escape(StringBuilder value, bool textBlock) {
      var next = this.Char(this._index + 1);
      switch (next) {
        case 'b': value.Append('\b'); break;
        case 't': value.Append('\t'); break;
        case 'n': value.Append('\n'); break;
        case 'f': value.Append('\f'); break;
        case 'r': value.Append('\r'); break;
        case 's': value.Append(' '); break;
        case '"': value.Append('"'); break;
        case '\'': value.Append('\''); break;
        case '\\': value.Append('\\'); break;
        case '\r' or '\n' when textBlock:
          if (next == '\r' && this.Char(this._index + 2) == '\n')
            ++this._index;

          break;
        case >= '0' and <= '7': {
          var limit = next <= '3' ? 3 : 2;
          var code = 0;
          var count = 0;
          while (count < limit && this.Char(this._index + 1 + count) is >= '0' and <= '7')
            code = code * 8 + this.Char(this._index + 1 + count++) - '0';

          value.Append((char)code);
          this._index += count + 1;
          return;
        }
        default:
          throw Failure("illegal escape character", this.At(this._index), this.At(this._index + 1), this._glued);
      }

      this._index += 2;
    }

    private void CharacterLiteral() {
      var start = this._index++;
      var value = new StringBuilder();
      var next = this.Char(this._index);
      if (next == '\'')
        this.Error("empty character literal", this.At(start), this.At(start));

      if (!this.Has(this._index) || IsLineEnd(next))
        this.Error("illegal line end in character literal", this.At(start), this.At(start));

      if (next == '\\')
        this.Escape(value, false);
      else
        value.Append(this.Char(this._index++));

      if (this.Char(this._index) != '\'')
        this.Error("unclosed character literal", this.At(start), this.At(start));

      ++this._index;
      this.Add(JavaTokenKind.Character, start, value.ToString());
    }

    private void StringLiteral() {
      var start = this._index++;
      var value = new StringBuilder();
      var template = false;
      while (this.Char(this._index) != '"') {
        if (!this.Has(this._index) || IsLineEnd(this.Char(this._index)))
          this.Error("unclosed string literal", this.At(start), this.At(start));

        if (this.Char(this._index) == '\\' && this.Char(this._index + 1) == '{') {
          template = true;
          this.Embedded(start, "unclosed string literal");
        } else if (this.Char(this._index) == '\\')
          this.Escape(value, false);
        else
          value.Append(this.Char(this._index++));
      }

      ++this._index;
      this.Add(template ? JavaTokenKind.Template : JavaTokenKind.String, start, template ? null : value.ToString());
    }

    /// <summary>Skips the embedded expression of a template, <c>\{…}</c>, to the brace that closes it.</summary>
    private void Embedded(int start, string unclosed) {
      this._index += 2;
      for (var depth = 1; depth > 0; ++this._index) {
        if (!this.Has(this._index))
          this.Error(unclosed, this.At(start), this.At(start));

        depth += this.Char(this._index) switch { '{' => 1, '}' => -1, _ => 0 };
      }
    }

    private void TextBlock() {
      var start = this._index;
      this._index += 3;
      while (this.Char(this._index) is ' ' or '\t' or '\f')
        ++this._index;

      if (!IsLineEnd(this.Char(this._index)))
        this.Error("illegal text block open delimiter sequence, missing line terminator", this.At(start), this.At(this._index));

      this._index += this.Char(this._index) == '\r' && this.Char(this._index + 1) == '\n' ? 2 : 1;
      var contentStart = this._index;
      var template = false;
      while (!(this.Char(this._index) == '"' && this.Char(this._index + 1) == '"' && this.Char(this._index + 2) == '"')) {
        if (!this.Has(this._index))
          this.Error("unclosed text block", this.At(start), this.At(start));

        if (this.Char(this._index) == '\\' && this.Char(this._index + 1) == '{') {
          template = true;
          this.Embedded(start, "unclosed text block");
        } else if (this.Char(this._index) == '\\')
          this.Escape(new StringBuilder(), true);
        else
          ++this._index;
      }

      var content = new string(this._chars, contentStart, this._index - contentStart);
      this._index += 3;
      this.Add(template ? JavaTokenKind.Template : JavaTokenKind.TextBlock, start, template ? null : TextBlockValue(content));
    }

    /// <summary>
    /// The value of a text block (§3.10.6): the line terminators made LF, the incidental white space -
    /// the indentation common to the lines that are not blank and to the line of the closing delimiter -
    /// and the white space at the ends of the lines stripped, and only then the escapes interpreted.
    /// </summary>
    private static string TextBlockValue(string content) {
      var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
      var last = lines.Length - 1;
      var closingAlone = lines[last].Trim(' ', '\t', '\f').Length == 0;
      var indent = int.MaxValue;
      for (var line = 0; line <= last; ++line) {
        var blank = lines[line].Trim(' ', '\t', '\f').Length == 0;
        if (blank && !(line == last && closingAlone))
          continue;

        indent = Math.Min(indent, lines[line].Length - lines[line].TrimStart(' ', '\t', '\f').Length);
      }

      var stripped = new StringBuilder();
      for (var line = 0; line <= last; ++line) {
        if (line == last && closingAlone)
          break;

        var text = lines[line];
        text = text.Length >= indent ? text[indent..] : "";
        stripped.Append(text.TrimEnd(' ', '\t', '\f'));
        if (line < last)
          stripped.Append('\n');
      }

      // The escapes of the stripped text, each checked where the block was scanned.
      var value = new StringBuilder();
      var escaped = stripped.ToString();
      for (var at = 0; at < escaped.Length; ++at) {
        if (escaped[at] != '\\') {
          value.Append(escaped[at]);
          continue;
        }

        value.Append(UnescapeAt(escaped, ref at));
      }

      return value.ToString();
    }

    /// <summary>The value of the escape at a backslash of a stripped text block, moving past it.</summary>
    private static string UnescapeAt(string text, ref int at) {
      var next = text[++at];
      switch (next) {
        case 'b': return "\b";
        case 't': return "\t";
        case 'n': return "\n";
        case 'f': return "\f";
        case 'r': return "\r";
        case 's': return " ";
        case '"': return "\"";
        case '\'': return "'";
        case '\\': return "\\";
        case >= '0' and <= '7': {
          var limit = next <= '3' ? 3 : 2;
          var code = 0;
          var count = 0;
          while (count < limit && at + count < text.Length && text[at + count] is >= '0' and <= '7')
            code = code * 8 + text[at + count++] - '0';

          at += count - 1;
          return ((char)code).ToString();
        }
        default:
          // The one escape left after the scan checked them: a line terminator, which joins the lines.
          return "";
      }
    }

  }

  /// <summary>A lexical error, which ends the tokens with its token.</summary>
  private sealed class LexicalError(JavaToken token) : Exception(token.Text) {

    public JavaToken Token { get; } = token;

  }

}
