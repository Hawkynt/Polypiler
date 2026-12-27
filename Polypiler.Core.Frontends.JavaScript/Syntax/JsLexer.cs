using System;
using System.Collections.Generic;
using System.Text;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.JavaScript.Syntax;

/// <summary>An error of the JavaScript syntax - of the scanner or of the parser - at an offset of the source.</summary>
internal sealed class JsSyntaxException(int offset, string message) : Exception(message) {

  /// <summary>The offset the error is at.</summary>
  public int Offset { get; } = offset;

}

/// <summary>The text of a JavaScript source with the offsets its lines start at, for the line and column of an offset.</summary>
internal sealed class JsSource {

  private readonly List<int> _lines = [0];

  /// <summary>Reads a source.</summary>
  /// <param name="text">The text, counted in UTF-16 units as ECMA-262 counts them.</param>
  public JsSource(string text) {
    this.Text = text;
    for (var index = 0; index < text.Length; ++index) {
      var ch = text[index];
      if (ch == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
        ++index;

      if (IsLineBreak(ch))
        _lines.Add(index + 1);
    }
  }

  /// <summary>The text.</summary>
  public string Text { get; }

  /// <summary>The 1-based line and 0-based column of an offset.</summary>
  public (int Line, int Column) Position(int offset) {
    var line = _lines.BinarySearch(offset);
    if (line < 0)
      line = ~line - 1;

    return (line + 1, offset - _lines[line]);
  }

  /// <summary>Where a token starts.</summary>
  public SourcePosition Start(int offset) {
    var (line, column) = this.Position(offset);
    return new SourcePosition(line, column, offset);
  }

  /// <summary>The message text of an error at an offset, with the offset spelled in as the oracle spells it.</summary>
  public string MessageAt(int offset, string text) {
    var (line, column) = this.Position(offset);
    return $"{text} ({line}:{column + 1})";
  }

  /// <summary>
  /// Names the token standing at an offset the way the oracle names it in a refusal: a reserved word
  /// and a punctuator quoted, an identifier introduced, a number, string or template by class alone.
  /// </summary>
  public string DescribeAt(int offset) {
    if (offset >= this.Text.Length)
      return "end of input";

    var ch = this.Text[offset];
    if (IsIdentifierStart(ch)) {
      var word = this.NameAt(offset);
      return IsReservedWord(word) ? $"token '{word}'" : $"identifier '{word}'";
    }

    if (ch == '#')
      return $"identifier '#{this.NameAt(offset + 1)}'";

    if (char.IsAsciiDigit(ch) || ch == '.' && offset + 1 < this.Text.Length && char.IsAsciiDigit(this.Text[offset + 1]))
      return "number";

    // Brackets and separators are tokens on their own - a run over them would spell `{}` where the
    // oracle says `{`; the operators keep their maximal munch.
    if (ch is '{' or '}' or '(' or ')' or '[' or ']' or ';' or ',' or ':')
      return $"token '{ch}'";

    return ch switch {
      '"' or '\'' => "string",
      '`' => "template",
      _ => $"token '{this.Text[offset..this.OperatorEnd(offset)]}'",
    };
  }

  private string NameAt(int offset) {
    var end = offset;
    while (end < this.Text.Length && IsIdentifierPart(this.Text[end]))
      ++end;

    return this.Text[offset..end];
  }

  /// <summary>Whether the word is one of the reserved words ECMA-262 never lets stand bare.</summary>
  internal static bool IsReservedWord(string word) => Reserved.Contains(word);

  private int OperatorEnd(int offset) {
    var end = offset;
    while (end < this.Text.Length && !char.IsWhiteSpace(this.Text[end]) && !IsIdentifierStart(this.Text[end]))
      ++end;

    return end;
  }

  private static bool IsIdentifierStart(char ch) => ch is '_' or '$' || char.IsLetter(ch) || ch > 127;

  private static bool IsIdentifierPart(char ch) => IsIdentifierStart(ch) || char.IsAsciiDigit(ch) || ch is '\u200c' or '\u200d';

  private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) {
    "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum",
    "export", "extends", "false", "finally", "for", "function", "if", "import", "in", "instanceof", "new", "null",
    "return", "super", "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while", "with",
  };

  private static bool IsLineBreak(char ch) => ch is '\n' or '\r' or '\u2028' or '\u2029';

}

/// <summary>
/// The scanner of JavaScript (ECMA-262 "Lexical goal"): identifiers with their escapes, the numbers in
/// every form of ES2022 with separators, bigints, strings, the regular expression read only where the
/// preceding token cannot end an expression, templates kept as their parts with the braces of their
/// interpolations handed to the parser and the scan resumed behind them, every punctuator by longest
/// match, and the line break before each token, which is where automatic semicolon insertion may cut.
/// Comments are skipped. An unterminated string or template gives the end of input as its token, as
/// the oracle does, and leaves the refusal to the parser.
/// </summary>
internal sealed class JsScanner {

  private readonly JsSource _source;
  private readonly string _text;
  private int _offset;
  private int _braceDepth;
  private bool _newlineBefore;
  private bool _inTemplate;
  private readonly List<int> _templateDepths = [];
  private readonly Stack<bool> _parens = new();
  private bool _pendingHeader;
  private bool _afterHeader;
  private (JsTokenKind Kind, string Text) _previous = (JsTokenKind.EndOfFile, string.Empty);

  /// <summary>Scans a source.</summary>
  public JsScanner(JsSource source) {
    _source = source;
    _text = source.Text;
  }

  /// <summary>The next token; the end of input, kept.</summary>
  public JsParserToken Next() {
    if (!_inTemplate)
      SkipTrivia();

    var start = _offset;
    var newline = _newlineBefore;
    _newlineBefore = false;
    var token = _inTemplate ? ReadTemplateChunk(start) : ReadToken(start);
    // Behind a dot every word is a plain name, which ends an expression whatever it spells.
    _previous = (token.Kind, token.Kind == JsTokenKind.Name && _previous.Kind is JsTokenKind.Period or JsTokenKind.QuestionDot ? string.Empty : token.Text);
    return new JsParserToken(token.Kind, _source.Start(start), _source.Start(_offset), token.Text, newline, token.Closed);
  }

  private (JsTokenKind Kind, string Text, bool Closed) ReadToken(int start) {
    if (start >= _text.Length)
      return (JsTokenKind.EndOfFile, string.Empty, false);

    var ch = _text[start];
    var afterHeader = _afterHeader;
    _afterHeader = false;
    if (IsIdentifierStart(ch) || ch == '\\') {
      var name = ReadIdentifierName();
      // The control keywords stand before their parenthesized header; the same words after a dot are
      // plain property names, behind which a slash divides.
      _pendingHeader = name is "if" or "while" or "for" or "with"
        && _previous.Kind is not (JsTokenKind.Period or JsTokenKind.QuestionDot);
      return (JsTokenKind.Name, name, false);
    }

    if (ch == '(') {
      _parens.Push(_pendingHeader);
      _pendingHeader = false;
      return ReadPunctuator(start);
    }

    if (ch == ')') {
      if (_parens.Count > 0)
        _afterHeader = _parens.Pop();

      _pendingHeader = false;
      return ReadPunctuator(start);
    }

    _pendingHeader = false;
    if (ch == '#') {
      ++_offset;
      if (_offset >= _text.Length || !IsIdentifierStart(_text[_offset]))
        throw Raise(start, "Invalid or unexpected token");

      var name = ReadIdentifierName();
      return (JsTokenKind.PrivateName, name, false);
    }

    if (char.IsAsciiDigit(ch) || (ch == '.' && _offset + 1 < _text.Length && char.IsAsciiDigit(_text[_offset + 1])))
      return ReadNumeric();

    if (ch is '"' or '\'')
      return (JsTokenKind.String, ReadString(), false);

    if (ch == '`') {
      ++_offset;
      return ReadTemplateChunk(start);
    }

    // A slash right after a control header opens a regular expression: what follows `if (a)` is a new
    // expression, never a division - the oracle reads it the same way.
    if (ch == '/' && (afterHeader || !JsTokens.EndsExpression(_previous.Kind, _previous.Text)))
      return (JsTokenKind.RegularExpression, ReadRegex(start), false);

    return ReadPunctuator(start);
  }

  private void SkipTrivia() {
    while (_offset < _text.Length) {
      var ch = _text[_offset];
      if (IsLineBreak(ch)) {
        _newlineBefore = true;
        if (ch == '\r' && _offset + 1 < _text.Length && _text[_offset + 1] == '\n')
          ++_offset;

        ++_offset;
        continue;
      }

      if (char.IsWhiteSpace(ch)) {
        ++_offset;
        continue;
      }

      if (ch == '/' && _offset + 1 < _text.Length) {
        if (_text[_offset + 1] == '/') {
          SkipLineComment(_offset + 2);
          continue;
        }

        if (_text[_offset + 1] == '*') {
          SkipBlockComment();
          continue;
        }
      }

      return;
    }
  }

  private void SkipLineComment(int from) {
    _offset = from;
    while (_offset < _text.Length && !IsLineBreak(_text[_offset]))
      ++_offset;
  }

  private void SkipBlockComment() {
    var start = _offset;
    var end = _text.IndexOf("*/", _offset + 2, StringComparison.Ordinal);
    if (end < 0)
      throw Raise(start, "Invalid or unexpected token");

    for (var index = _offset + 2; index < end; ++index)
      if (IsLineBreak(_text[index])) {
        _newlineBefore = true;
        if (_text[index] == '\r')
          ++index;
      }

    _offset = end + 2;
  }

  private string ReadIdentifierName() {
    var text = new StringBuilder();
    while (_offset < _text.Length) {
      var ch = _text[_offset];
      if (ch == '\\') {
        ++_offset;
        text.Append(ReadEscape());
        continue;
      }

      if (text.Length == 0 ? IsIdentifierStart(ch) : IsIdentifierPart(ch)) {
        ++_offset;
        text.Append(ch);
        continue;
      }

      break;
    }

    return text.ToString();
  }

  /// <summary>Reads a <c>u</c> escape or an <c>x</c> escape, the way a name or a string spells one.</summary>
  private string ReadEscape() {
    if (_offset < _text.Length && _text[_offset] == 'u')
      return ReadUnicodeEscape();

    if (_offset < _text.Length && _text[_offset] == 'x') {
      ++_offset;
      var value = ReadHexDigits(2);
      return char.ToString((char)value);
    }

    throw Raise(_offset - 1, "Invalid escape sequence");
  }

  private string ReadUnicodeEscape() {
    ++_offset;
    if (_offset < _text.Length && _text[_offset] == '{') {
      ++_offset;
      var value = ReadHexDigits(-1);
      if (_offset >= _text.Length || _text[_offset] != '}')
        throw Raise(_offset, "Invalid Unicode escape sequence");

      ++_offset;
      if (value is > 0x10FFFF or < 0)
        throw Raise(_offset, "Code point out of bounds");

      return value <= 0xFFFF ? ((char)value).ToString() : char.ConvertFromUtf32(value);
    }

    return ((char)ReadHexDigits(4)).ToString();
  }

  private int ReadHexDigits(int count) {
    var value = 0;
    var read = 0;
    while (_offset < _text.Length && char.IsAsciiHexDigit(_text[_offset]) && (count < 0 || read < count)) {
      value = (value << 4) + GetHexValue(_text[_offset]);
      ++_offset;
      ++read;
    }

    if (read == 0 || (count > 0 && read < count))
      throw Raise(_offset, "Invalid escape sequence");

    return value;
  }

  private static int GetHexValue(char ch) => ch switch {
    >= '0' and <= '9' => ch - '0',
    >= 'a' and <= 'f' => ch - 'a' + 10,
    _ => ch - 'A' + 10,
  };

  private (JsTokenKind Kind, string Text, bool Closed) ReadNumeric() {
    var start = _offset;
    var radix = _text[start] != '0' || start + 1 >= _text.Length ? 10 : _text[start + 1] switch {
      'x' or 'X' => 16,
      'o' or 'O' => 8,
      'b' or 'B' => 2,
      _ => 10,
    };
    var whole = true;
    if (radix != 10) {
      _offset += 2;
      if (ReadDigits(radix) == 0)
        throw Raise(start, "Invalid or unexpected token");
    } else
      whole = ReadDecimal(start);

    var kind = JsTokenKind.Numeric;
    if (whole && _offset < _text.Length && _text[_offset] == 'n') {
      ++_offset;
      kind = JsTokenKind.BigInt;
    }

    // What follows a number starts a token of its own only behind something that is no name and no digit.
    if (_offset < _text.Length && (IsIdentifierStart(_text[_offset]) || radix == 10 && _text[_offset] == '\\'))
      throw Raise(start, "Invalid or unexpected token");

    return (kind, _text[start.._offset], false);
  }

  /// <summary>Reads a decimal number, a legacy octal one among them; whether an <c>n</c> may make it a bigint.</summary>
  private bool ReadDecimal(int start) {
    var leadingZero = _text[start] == '0' && start + 1 < _text.Length;
    if (leadingZero && _text[start + 1] == '_')
      throw Raise(start + 1, "Numeric separator can not be used after leading 0");

    var legacy = leadingZero && char.IsAsciiDigit(_text[start + 1]);
    ReadDigits(10);
    if (legacy && _text.AsSpan(start, _offset - start).IndexOfAnyExceptInRange('0', '7') < 0)
      return false;

    var whole = !legacy;
    if (_offset < _text.Length && _text[_offset] == '.') {
      ++_offset;
      whole = false;
      ReadDigits(10);
    }

    if (_offset < _text.Length && _text[_offset] is 'e' or 'E') {
      ++_offset;
      whole = false;
      if (_offset < _text.Length && _text[_offset] is '+' or '-')
        ++_offset;

      if (ReadDigits(10) == 0)
        throw Raise(start, "Invalid or unexpected token");
    }

    return whole;
  }

  /// <summary>Reads digits with single separators between them, and gives how many characters they are.</summary>
  private int ReadDigits(int radix) {
    var start = _offset;
    for (; _offset < _text.Length; ++_offset) {
      var ch = _text[_offset];
      if (ch == '_' && _offset > start) {
        if (_text[_offset - 1] == '_')
          throw Raise(_offset, "Only one underscore is allowed as numeric separator");
      } else if (!char.IsAsciiHexDigit(ch) || GetHexValue(ch) >= radix)
        break;
    }

    if (_offset > start && _text[_offset - 1] == '_')
      throw Raise(_offset - 1, "Numeric separators are not allowed at the end of numeric literals");

    return _offset - start;
  }

  private string ReadString() {
    var quote = _offset;
    var closing = _text[_offset++];
    var text = new StringBuilder();
    while (true) {
      if (_offset >= _text.Length)
        throw Raise(quote, "Invalid or unexpected token");

      var ch = _text[_offset];
      if (ch == closing) {
        ++_offset;
        return text.ToString();
      }

      if (IsLineBreak(ch))
        throw Raise(quote, "Invalid or unexpected token");

      if (ch != '\\') {
        text.Append(ch);
        ++_offset;
        continue;
      }

      ++_offset;
      AppendStringEscape(text);
    }
  }

  private void AppendStringEscape(StringBuilder text) {
    var ch = _offset >= _text.Length ? '\0' : _text[_offset];
    switch (ch) {
      case 'n':
        text.Append('\n');
        ++_offset;
        return;
      case 't':
        text.Append('\t');
        ++_offset;
        return;
      case 'r':
        text.Append('\r');
        ++_offset;
        return;
      case 'b':
        text.Append('\b');
        ++_offset;
        return;
      case 'f':
        text.Append('\f');
        ++_offset;
        return;
      case 'v':
        text.Append('\v');
        ++_offset;
        return;
      case '0' when _offset + 1 >= _text.Length || !char.IsAsciiDigit(_text[_offset + 1]):
        text.Append('\0');
        ++_offset;
        return;
      case 'x' or 'u':
        text.Append(ReadEscape());
        return;
      case '\r':
        ++_offset;
        if (_offset < _text.Length && _text[_offset] == '\n')
          ++_offset;

        _newlineBefore = true;
        return;
      case '\n':
        ++_offset;
        _newlineBefore = true;
        return;
      default:
        if (ch >= '1' && ch <= '7') {
          text.Append((char)ReadOctalEscape());
          return;
        }

        if (ch == '\0')
          return;

        text.Append(ch);
        ++_offset;
        return;
    }
  }

  private int ReadOctalEscape() {
    var value = 0;
    var read = 0;
    while (_offset < _text.Length && _text[_offset] is >= '0' and <= '7' && read < 3) {
      value = (value << 3) + (_text[_offset] - '0');
      ++_offset;
      ++read;
    }

    return value;
  }

  private (JsTokenKind Kind, string Text, bool Closed) ReadTemplateChunk(int start) {
    _inTemplate = false;
    var text = new StringBuilder();
    while (true) {
      if (_offset >= _text.Length)
        throw Raise(_text.Length, "Unexpected end of input");

      var ch = _text[_offset];
      if (ch == '`') {
        ++_offset;
        return (JsTokenKind.TemplateEnd, text.ToString(), true);
      }

      if (ch == '$' && _offset + 1 < _text.Length && _text[_offset + 1] == '{') {
        _offset += 2;
        _templateDepths.Add(_braceDepth);
        ++_braceDepth;
        return (JsTokenKind.TemplateMid, text.ToString(), false);
      }

      if (ch == '\\') {
        ++_offset;
        if (_offset < _text.Length) {
          text.Append('\\');
          text.Append(_text[_offset]);
          if (_text[_offset] == '\r' && _offset + 1 < _text.Length && _text[_offset + 1] == '\n')
            ++_offset;

          ++_offset;
        }

        continue;
      }

      if (ch == '\r' && _offset + 1 < _text.Length && _text[_offset + 1] == '\n') {
        text.Append("\r\n");
        _offset += 2;
        continue;
      }

      text.Append(ch);
      ++_offset;
    }
  }

  private string ReadRegex(int start) {
    ++_offset;
    var inClass = false;
    while (true) {
      if (_offset >= _text.Length || IsLineBreak(_text[_offset]))
        throw Raise(start, "Invalid regular expression: missing /");

      var ch = _text[_offset];
      if (ch == '\\') {
        _offset += 2;
        continue;
      }

      if (ch == '[')
        inClass = true;
      else if (ch == ']')
        inClass = false;
      else if (ch == '/' && !inClass)
        break;

      ++_offset;
    }

    ++_offset;
    var flagsStart = _offset;
    while (_offset < _text.Length && char.IsLetter(_text[_offset]))
      ++_offset;

    return _text[start.._offset];
  }

  private (JsTokenKind Kind, string Text, bool Closed) ReadPunctuator(int start) {
    var ch = _text[start];
    var two = start + 1 < _text.Length ? _text[start + 1] : '\0';
    var three = start + 2 < _text.Length ? _text[start + 2] : '\0';
    var four = start + 3 < _text.Length ? _text[start + 3] : '\0';
    switch (ch) {
      case '(':
        ++_offset;
        return (JsTokenKind.OpenParen, "(", false);
      case ')':
        ++_offset;
        return (JsTokenKind.CloseParen, ")", false);
      case '[':
        ++_offset;
        return (JsTokenKind.OpenBracket, "[", false);
      case ']':
        ++_offset;
        return (JsTokenKind.CloseBracket, "]", false);
      case '{':
        ++_offset;
        ++_braceDepth;
        return (JsTokenKind.OpenBrace, "{", false);
      case '}':
        ++_offset;
        --_braceDepth;
        if (_templateDepths.Count > 0 && _braceDepth == _templateDepths[^1]) {
          _templateDepths.RemoveAt(_templateDepths.Count - 1);
          _inTemplate = true;
        }

        return (JsTokenKind.CloseBrace, "}", false);
      case ';':
        ++_offset;
        return (JsTokenKind.Semicolon, ";", false);
      case ',':
        ++_offset;
        return (JsTokenKind.Comma, ",", false);
      case ':':
        ++_offset;
        return (JsTokenKind.Colon, ":", false);
      case '.':
        if (two == '.' && three == '.') {
          _offset += 3;
          return (JsTokenKind.Ellipsis, "...", false);
        }

        ++_offset;
        return (JsTokenKind.Period, ".", false);
      case '?':
        if (two == '?' && three == '=') {
          _offset += 3;
          return (JsTokenKind.CoalesceAssign, "??=", false);
        }

        if (two == '?') {
          _offset += 2;
          return (JsTokenKind.Coalesce, "??", false);
        }

        if (two == '.' && !char.IsAsciiDigit(three)) {
          _offset += 2;
          return (JsTokenKind.QuestionDot, "?.", false);
        }

        ++_offset;
        return (JsTokenKind.Question, "?", false);
      case '=':
        if (two == '=' && three == '=') {
          _offset += 3;
          return (JsTokenKind.StrictEqual, "===", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.Equal, "==", false);
        }

        if (two == '>') {
          _offset += 2;
          return (JsTokenKind.Arrow, "=>", false);
        }

        ++_offset;
        return (JsTokenKind.Assign, "=", false);
      case '!':
        if (two == '=' && three == '=') {
          _offset += 3;
          return (JsTokenKind.StrictNotEqual, "!==", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.NotEqual, "!=", false);
        }

        ++_offset;
        return (JsTokenKind.Not, "!", false);
      case '+':
        if (two == '+') {
          _offset += 2;
          return (JsTokenKind.Increment, "++", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.PlusAssign, "+=", false);
        }

        ++_offset;
        return (JsTokenKind.Plus, "+", false);
      case '-':
        if (two == '-') {
          _offset += 2;
          return (JsTokenKind.Decrement, "--", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.MinusAssign, "-=", false);
        }

        ++_offset;
        return (JsTokenKind.Minus, "-", false);
      case '*':
        if (two == '*' && three == '=') {
          _offset += 3;
          return (JsTokenKind.ExponentAssign, "**=", false);
        }

        if (two == '*') {
          _offset += 2;
          return (JsTokenKind.Exponent, "**", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.MultiplyAssign, "*=", false);
        }

        ++_offset;
        return (JsTokenKind.Multiply, "*", false);
      case '/':
        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.DivideAssign, "/=", false);
        }

        ++_offset;
        return (JsTokenKind.Divide, "/", false);
      case '%':
        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.RemainderAssign, "%=", false);
        }

        ++_offset;
        return (JsTokenKind.Remainder, "%", false);
      case '&':
        if (two == '&' && three == '=') {
          _offset += 3;
          return (JsTokenKind.LogicalAndAssign, "&&=", false);
        }

        if (two == '&') {
          _offset += 2;
          return (JsTokenKind.LogicalAnd, "&&", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.BitwiseAndAssign, "&=", false);
        }

        ++_offset;
        return (JsTokenKind.BitwiseAnd, "&", false);
      case '|':
        if (two == '|' && three == '=') {
          _offset += 3;
          return (JsTokenKind.LogicalOrAssign, "||=", false);
        }

        if (two == '|') {
          _offset += 2;
          return (JsTokenKind.LogicalOr, "||", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.BitwiseOrAssign, "|=", false);
        }

        ++_offset;
        return (JsTokenKind.BitwiseOr, "|", false);
      case '^':
        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.BitwiseXorAssign, "^=", false);
        }

        ++_offset;
        return (JsTokenKind.BitwiseXor, "^", false);
      case '~':
        ++_offset;
        return (JsTokenKind.BitwiseNot, "~", false);
      case '<':
        if (two == '<' && three == '=') {
          _offset += 3;
          return (JsTokenKind.LeftShiftAssign, "<<=", false);
        }

        if (two == '<') {
          _offset += 2;
          return (JsTokenKind.LeftShift, "<<", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.LessThanOrEqual, "<=", false);
        }

        ++_offset;
        return (JsTokenKind.LessThan, "<", false);
      case '>':
        if (two == '>' && three == '>' && four == '=') {
          _offset += 4;
          return (JsTokenKind.UnsignedRightShiftAssign, ">>>=", false);
        }

        if (two == '>' && three == '>') {
          _offset += 3;
          return (JsTokenKind.UnsignedRightShift, ">>>", false);
        }

        if (two == '>' && three == '=') {
          _offset += 3;
          return (JsTokenKind.RightShiftAssign, ">>=", false);
        }

        if (two == '>') {
          _offset += 2;
          return (JsTokenKind.RightShift, ">>", false);
        }

        if (two == '=') {
          _offset += 2;
          return (JsTokenKind.GreaterThanOrEqual, ">=", false);
        }

        ++_offset;
        return (JsTokenKind.GreaterThan, ">", false);
      default:
        throw Raise(start, "Invalid or unexpected token");
    }
  }

  private static bool IsIdentifierStart(char ch) => char.IsLetter(ch) || ch is '$' or '_' || (ch >= '\u0080' && !char.IsWhiteSpace(ch));

  private static bool IsIdentifierPart(char ch) => char.IsLetterOrDigit(ch) || ch is '$' or '_' || ch == '\u200c' || ch == '\u200d' || (ch >= '\u0080' && !char.IsWhiteSpace(ch));

  private static bool IsLineBreak(char ch) => ch is '\n' or '\r' or '\u2028' or '\u2029';

  private JsSyntaxException Raise(int offset, string text) => new(offset, _source.MessageAt(offset, text));

}

/// <summary>The scanner as a parser's token source.</summary>
internal sealed class JsLexer(JsSource source) : ITokenSource<JsParserToken> {

  private readonly JsScanner _scanner = new(source);

  /// <inheritdoc/>
  public JsParserToken Next() => _scanner.Next();

}
