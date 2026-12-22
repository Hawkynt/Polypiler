using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Polypiler.Core.Frontends.C.Syntax;

/// <summary>What the lexer made of a source: the tokens, the lexical errors and what the source names outside the subset, and the standard headers it includes.</summary>
/// <param name="Tokens">The tokens, the last of them the end.</param>
/// <param name="Issues">The lexical errors clang reports and the constructs outside the subset, in source order.</param>
/// <param name="Includes">The standard headers included, each with the index of the first token after its directive.</param>
public sealed record CLexed(List<CToken> Tokens, List<CSyntaxException> Issues, List<(int TokenIndex, string Header)> Includes);

/// <summary>
/// Cuts C source into tokens (ISO/IEC 9899:2018 §5.1.1.2 phases 1 to 3, §6.4) as clang does with
/// <c>-std=c17</c>: trigraphs replaced and lines spliced first, comments and white space dropped,
/// then identifiers, keywords, constants, string literals and punctuators, digraphs held as the
/// punctuators they spell. Of the preprocessor the lexer takes what needs no macro: <c>#include</c>
/// of a standard header, whose typedef names the parser knows and whose keyword macros the lexer
/// reads as the keywords they stand for, <c>#pragma</c>, <c>#line</c> and the line markers, which it
/// skips; any other directive is named as outside the subset. A lexical error clang reports is an
/// issue at clang's place, and the tokens go on as clang's do.
/// </summary>
public static class CLexer {

  /// <summary>The keywords of C17 (§6.4.1).</summary>
  public static IReadOnlySet<string> Keywords { get; } = new HashSet<string>(StringComparer.Ordinal) {
    "auto", "break", "case", "char", "const", "continue", "default", "do", "double", "else", "enum", "extern", "float", "for", "goto",
    "if", "inline", "int", "long", "register", "restrict", "return", "short", "signed", "sizeof", "static", "struct", "switch",
    "typedef", "union", "unsigned", "void", "volatile", "while", "_Alignas", "_Alignof", "_Atomic", "_Bool", "_Complex", "_Generic",
    "_Imaginary", "_Noreturn", "_Static_assert", "_Thread_local"
  };

  /// <summary>The keywords of C23 clang takes in C17 as extensions, which the grammar names (C23 §6.4.1).</summary>
  private static readonly HashSet<string> _c23Keywords = new(StringComparer.Ordinal) { "_BitInt", "_Decimal32", "_Decimal64", "_Decimal128" };

  /// <summary>The GNU keywords clang takes in C17, which the grammar names.</summary>
  private static readonly HashSet<string> _gnuKeywords = new(StringComparer.Ordinal) {
    "__attribute__", "__attribute", "__asm__", "__asm", "__extension__", "__typeof__", "__typeof", "__int128", "__label__", "__real__",
    "__real", "__imag__", "__imag", "__auto_type", "__inline__", "__inline", "__restrict__", "__restrict", "__volatile__", "__volatile",
    "__const__", "__const", "__signed__", "__signed", "__alignof__", "__alignof", "__thread", "__complex__", "__complex", "__builtin_va_arg",
    "__builtin_offsetof", "__builtin_types_compatible_p", "__builtin_choose_expr", "__builtin_convertvector", "__builtin_bit_cast"
  };

  /// <summary>The macros of the standard headers that stand for a keyword or a punctuator (§7.2, §7.3, §7.9, §7.15, §7.16, §7.17, §7.18, §7.19, §7.23, §7.26).</summary>
  private static readonly Dictionary<string, (string Name, CTokenKind Kind, string Text)[]> _headerMacros = new(StringComparer.Ordinal) {
    ["assert.h"] = [("static_assert", CTokenKind.Keyword, "_Static_assert")],
    ["complex.h"] = [("complex", CTokenKind.Keyword, "_Complex"), ("imaginary", CTokenKind.Keyword, "_Imaginary")],
    ["tgmath.h"] = [("complex", CTokenKind.Keyword, "_Complex"), ("imaginary", CTokenKind.Keyword, "_Imaginary")],
    ["iso646.h"] = [
      ("and", CTokenKind.Symbol, "&&"), ("and_eq", CTokenKind.Symbol, "&="), ("bitand", CTokenKind.Symbol, "&"), ("bitor", CTokenKind.Symbol, "|"),
      ("compl", CTokenKind.Symbol, "~"), ("not", CTokenKind.Symbol, "!"), ("not_eq", CTokenKind.Symbol, "!="), ("or", CTokenKind.Symbol, "||"),
      ("or_eq", CTokenKind.Symbol, "|="), ("xor", CTokenKind.Symbol, "^"), ("xor_eq", CTokenKind.Symbol, "^=")
    ],
    ["stdalign.h"] = [("alignas", CTokenKind.Keyword, "_Alignas"), ("alignof", CTokenKind.Keyword, "_Alignof")],
    ["stdarg.h"] = [("va_arg", CTokenKind.Keyword, "va_arg")],
    ["stdbool.h"] = [("bool", CTokenKind.Keyword, "_Bool"), ("true", CTokenKind.Integer, "true"), ("false", CTokenKind.Integer, "false")],
    ["stddef.h"] = [("offsetof", CTokenKind.Keyword, "offsetof")],
    ["stdnoreturn.h"] = [("noreturn", CTokenKind.Keyword, "_Noreturn")],
    ["threads.h"] = [("thread_local", CTokenKind.Keyword, "_Thread_local")]
  };

  /// <summary>The punctuators, longest first, digraphs among them (§6.4.6).</summary>
  private static readonly string[] _punctuators = [
    "%:%:", "...", "<<=", ">>=", "->", "++", "--", "<<", ">>", "<=", ">=", "==", "!=", "&&", "||", "*=", "/=", "%=", "+=", "-=", "&=", "^=", "|=",
    "##", "<:", ":>", "<%", "%>", "%:", "[", "]", "(", ")", "{", "}", ".", "&", "*", "+", "-", "~", "!", "/", "%", "<", ">", "^", "|", "?", ":",
    ";", "=", ",", "#"
  ];

  /// <summary>The punctuator a digraph spells (§6.4.6 ¶3).</summary>
  private static readonly Dictionary<string, string> _digraphs = new(StringComparer.Ordinal) {
    ["<:"] = "[", [":>"] = "]", ["<%"] = "{", ["%>"] = "}", ["%:"] = "#", ["%:%:"] = "##"
  };

  /// <summary>The character a trigraph stands for (§5.2.1.1).</summary>
  private static readonly Dictionary<char, char> _trigraphs = new() {
    ['='] = '#', ['('] = '[', ['/'] = '\\', [')'] = ']', ['\''] = '^', ['<'] = '{', ['!'] = '|', ['>'] = '}', ['-'] = '~'
  };

  /// <summary>The braces clang nests at most (its <c>-fbracket-depth</c>); the next one is its fatal error.</summary>
  public const int MaxBraceDepth = 2048;

  /// <summary>Cuts a source into tokens.</summary>
  /// <param name="text">The source.</param>
  /// <returns>The tokens, the issues and the included headers.</returns>
  public static CLexed Tokens(string text) => new Scanner(text).Run();

  /// <summary>The macros a standard header defines that stand for a keyword or a punctuator, by name.</summary>
  internal static IEnumerable<(string Name, CTokenKind Kind, string Text)> MacrosOf(string header)
    => _headerMacros.TryGetValue(header, out var macros) ? macros : [];

  private sealed class Scanner {

    private readonly string _raw;

    /// <summary>The source after trigraphs are replaced and lines spliced (phases 1 and 2).</summary>
    private readonly char[] _chars;

    /// <summary>Per translated character, and one past the last, the raw index it starts at.</summary>
    private readonly int[] _rawStart;

    /// <summary>Per translated character, the raw index just after its own spelling: one character, or the three of a trigraph.</summary>
    private readonly int[] _rawEnd;

    private readonly int _length;

    private readonly int[] _lineOfRaw;

    private readonly int[] _columnOfRaw;

    private readonly List<CToken> _tokens = [];

    private readonly List<CSyntaxException> _issues = [];

    private readonly List<(int, string)> _includes = [];

    /// <summary>The macros of the headers included so far, by name.</summary>
    private readonly Dictionary<string, (CTokenKind Kind, string Text)> _macros = new(StringComparer.Ordinal);

    private int _index;

    private bool _atLineStart = true;

    private int _braceDepth;

    public Scanner(string raw) {
      this._raw = raw;
      (this._chars, this._rawStart, this._rawEnd, this._length) = Translate(raw);
      (this._lineOfRaw, this._columnOfRaw) = Positions(raw);
    }

    /// <summary>
    /// Phases 1 and 2: a trigraph is the character it stands for, and a backslash that a line break
    /// follows - after spaces or tabs, as clang takes - is dropped with the line break.
    /// </summary>
    private static (char[] Chars, int[] RawStart, int[] RawEnd, int Length) Translate(string raw) {
      var chars = new char[raw.Length];
      var rawStart = new int[raw.Length + 1];
      var rawEnd = new int[raw.Length + 1];
      var length = 0;
      for (var at = 0; at < raw.Length;) {
        var character = raw[at];
        var width = 1;
        if (character == '?' && at + 2 < raw.Length && raw[at + 1] == '?' && _trigraphs.TryGetValue(raw[at + 2], out var replaced)) {
          character = replaced;
          width = 3;
        }

        if (character == '\\') {
          var after = at + width;
          while (after < raw.Length && raw[after] is ' ' or '\t')
            ++after;

          if (after < raw.Length && raw[after] is '\n' or '\r') {
            at = after + (raw[after] == '\r' && after + 1 < raw.Length && raw[after + 1] == '\n' ? 2 : 1);
            continue;
          }
        }

        rawStart[length] = at;
        rawEnd[length] = at + width;
        chars[length++] = character;
        at += width;
      }

      rawStart[length] = raw.Length;
      rawEnd[length] = raw.Length;
      return (chars, rawStart, rawEnd, length);
    }

    /// <summary>Per raw index, and one past the end, its line and column as clang counts them: a line ends at LF, CR or CR LF; a column is a byte of UTF-8.</summary>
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

        var character = raw[at];
        if (character == '\n' || character == '\r' && !(at + 1 < raw.Length && raw[at + 1] == '\n')) {
          ++line;
          column = 1;
        } else if (character != '\r')
          column += character switch {
            < '\u0080' => 1,
            < 'ࠀ' => 2,
            _ when char.IsHighSurrogate(character) => 4,
            _ when char.IsLowSurrogate(character) => 0,
            _ => 3
          };
      }

      return (lines, columns);
    }

    private CPosition RawPosition(int raw) => new(this._lineOfRaw[raw], this._columnOfRaw[raw]);

    private CPosition PositionOf(int index) => this.RawPosition(this._rawStart[index]);

    /// <summary>Where a token that ends before a translated index ends: just after the raw spelling of its last character.</summary>
    private CPosition EndOf(int index) => this.RawPosition(this._rawEnd[index - 1]);

    private char At(int index) => index < this._length ? this._chars[index] : '\0';

    private bool AtEnd(int index) => index >= this._length;

    public CLexed Run() {
      while (true) {
        this.SkipSpace();
        if (this.AtEnd(this._index))
          break;

        var start = this._index;
        var character = this.At(start);
        if (this._atLineStart && (character == '#' && this.At(start + 1) != '#' || character == '%' && this.At(start + 1) == ':' && !this.Matches(start + 2, "%:"))) {
          this.Directive(start);
          continue;
        }

        this._atLineStart = false;
        if (char.IsAsciiDigit(character) || character == '.' && char.IsAsciiDigit(this.At(start + 1)))
          this.Number(start);
        else if (character == '\'')
          this.Quoted(start, start, '\'', "");
        else if (character == '"')
          this.Quoted(start, start, '"', "");
        else if (IsIdentifierStart(character) || character == '\\' && this.At(start + 1) is 'u' or 'U')
          this.Identifier(start);
        else
          this.Punctuator(start);
      }

      this._tokens.Add(new(CTokenKind.End, "", this.EndPosition(), this.EndPosition()));
      return new(this._tokens, this._issues, this._includes);
    }

    /// <summary>Where clang puts the end of a file: at its end, one line break at the end left out.</summary>
    private CPosition EndPosition() {
      var end = this._raw.Length;
      if (end > 0 && this._raw[end - 1] is '\n' or '\r') {
        var last = this._raw[--end];
        if (end > 0 && this._raw[end - 1] is '\n' or '\r' && this._raw[end - 1] != last)
          --end;
      }

      return this.RawPosition(end);
    }

    private static bool IsIdentifierStart(char character) => char.IsAsciiLetter(character) || character is '_' or '$' || character >= '\u0080';

    private static bool IsIdentifierPart(char character) => IsIdentifierStart(character) || char.IsAsciiDigit(character);

    /// <summary>White space and comments; a NUL is white space, as clang ignores it.</summary>
    private void SkipSpace() {
      while (!this.AtEnd(this._index)) {
        var character = this.At(this._index);
        if (character is '\n' or '\r') {
          this._atLineStart = true;
          ++this._index;
        } else if (character is ' ' or '\t' or '\v' or '\f' or '\0')
          ++this._index;
        else if (character == '/' && this.At(this._index + 1) == '/') {
          while (!this.AtEnd(this._index) && this.At(this._index) is not ('\n' or '\r'))
            ++this._index;
        } else if (character == '/' && this.At(this._index + 1) == '*') {
          var start = this._index;
          this._index += 2;
          while (!this.AtEnd(this._index) && !(this.At(this._index) == '*' && this.At(this._index + 1) == '/'))
            ++this._index;

          if (this.AtEnd(this._index)) {
            this._issues.Add(new("unterminated /* comment", this.PositionOf(start)));
            return;
          }

          this._index += 2;
        } else
          return;
      }
    }

    // ---------------------------------------------------------------------------------------------
    // The preprocessor's directives

    private void Directive(int start) {
      this._index = start + (this.At(start) == '#' ? 1 : 2);
      this.SkipHorizontal();
      var nameStart = this._index;
      while (IsIdentifierPart(this.At(this._index)) && !this.AtEnd(this._index))
        ++this._index;

      var name = new string(this._chars, nameStart, this._index - nameStart);
      switch (name) {
        case "":
        case "pragma":
        case "line":
        case var _ when char.IsAsciiDigit(name[0]):
          break;
        case "include":
          this.Include();
          break;
        default:
          this._issues.Add(new($"the preprocessor directive '#{name}'", this.PositionOf(start), outsideSubset: true));
          break;
      }

      this.SkipLine();
    }

    /// <summary>
    /// An <c>#include</c>: a standard header's name is remembered with the index of the next token; any
    /// other header is outside the subset, as the frontend reads no file but the source.
    /// </summary>
    private void Include() {
      this.SkipHorizontal();
      var open = this.At(this._index);
      if (open is not ('<' or '"') || this.AtEnd(this._index)) {
        this._issues.Add(new("expected \"FILENAME\" or <FILENAME>", this.AtEnd(this._index) ? this.EndOf(this._index) : this.PositionOf(this._index)));
        return;
      }

      var start = ++this._index;
      while (!this.AtEnd(this._index) && this.At(this._index) is not ('>' or '"' or '\n' or '\r'))
        ++this._index;

      var header = new string(this._chars, start, this._index - start);
      if (open == '<' && this.At(this._index) != '>') {
        this._issues.Add(new("expected '>'", this.AtEnd(this._index) ? this.EndOf(this._index) : this.PositionOf(this._index)));
        return;
      }

      if (open == '"' || !CStandardHeaders.IsStandard(header)) {
        this._issues.Add(new($"the header {open}{header}{(open == '"' ? '"' : '>')}, which is no standard header (the frontend reads the source alone)", this.PositionOf(start - 1), outsideSubset: true));
        return;
      }

      this._includes.Add((this._tokens.Count, header));
      foreach (var (macro, kind, text) in MacrosOf(header))
        this._macros[macro] = (kind, text);
    }

    private void SkipHorizontal() {
      while (!this.AtEnd(this._index)) {
        if (this.At(this._index) is ' ' or '\t' or '\v' or '\f')
          ++this._index;
        else if (this.At(this._index) == '/' && this.At(this._index + 1) == '*') {
          var comment = this._index;
          this._index += 2;
          while (!this.AtEnd(this._index) && !(this.At(this._index) == '*' && this.At(this._index + 1) == '/'))
            ++this._index;

          if (this.AtEnd(this._index))
            this._issues.Add(new("unterminated /* comment", this.PositionOf(comment)));

          this._index = Math.Min(this._index + 2, this._length);
        } else
          return;
      }
    }

    /// <summary>The rest of a directive's line, its comments included, which may cross lines.</summary>
    private void SkipLine() {
      while (!this.AtEnd(this._index) && this.At(this._index) is not ('\n' or '\r')) {
        if (this.At(this._index) == '/' && this.At(this._index + 1) is '*' or '/') {
          if (this.At(this._index + 1) == '/')
            return;

          this.SkipHorizontal();
          continue;
        }

        ++this._index;
      }
    }

    // ---------------------------------------------------------------------------------------------
    // Tokens

    private void Add(CTokenKind kind, string text, int start, int end, string? spelling = null)
      => this._tokens.Add(new(kind, text, this.PositionOf(start), this.EndOf(end)) { Spelling = spelling ?? text });

    private string Text(int start, int end) => new(this._chars, start, end - start);

    private void Identifier(int start) {
      var end = start;
      var extended = false;
      while (!this.AtEnd(end)) {
        var character = this.At(end);
        if (character == '\\' && this.At(end + 1) is 'u' or 'U') {
          extended = true;
          end += 2;
        } else if (IsIdentifierPart(character)) {
          extended |= character >= '\u0080';
          ++end;
        } else
          break;
      }

      var text = this.Text(start, end);
      this._index = end;
      var next = this.At(end);
      if (next == '"' && text is "L" or "u" or "U" or "u8") {
        this.Quoted(start, end, '"', text);
        return;
      }

      if (next == '\'' && text is "L" or "u" or "U" or "u8") {
        if (text == "u8")
          this._issues.Add(new("a UTF-8 character constant (C23)", this.PositionOf(start), outsideSubset: true));

        this.Quoted(start, end, '\'', text);
        return;
      }

      if (extended)
        this._issues.Add(new($"an identifier with a universal character name or a character outside the basic character set, '{text}'", this.PositionOf(start), outsideSubset: true));
      else if (_c23Keywords.Contains(text))
        this._issues.Add(new($"'{text}' (C23)", this.PositionOf(start), outsideSubset: true));
      else if (_gnuKeywords.Contains(text))
        this._issues.Add(new($"the GNU extension '{text}'", this.PositionOf(start), outsideSubset: true));

      if (this._macros.TryGetValue(text, out var macro))
        this.Add(macro.Kind, macro.Text, start, end, text);
      else
        this.Add(Keywords.Contains(text) ? CTokenKind.Keyword : CTokenKind.Identifier, text, start, end);
    }

    private void Punctuator(int start) {
      foreach (var punctuator in _punctuators) {
        if (!this.Matches(start, punctuator))
          continue;

        var end = start + punctuator.Length;
        var text = _digraphs.TryGetValue(punctuator, out var spelled) ? spelled : punctuator;
        this._index = end;
        this.Add(CTokenKind.Symbol, text, start, end, punctuator);
        if (text == "{" && ++this._braceDepth == MaxBraceDepth + 1)
          this._issues.Add(new($"bracket nesting level exceeded maximum of {MaxBraceDepth}", this.PositionOf(start)));
        else if (text == "}" && this._braceDepth > 0)
          --this._braceDepth;

        return;
      }

      this._index = start + 1;
      this.Add(CTokenKind.Unknown, this.Text(start, start + 1), start, start + 1);
    }

    private bool Matches(int start, string text) {
      for (var offset = 0; offset < text.Length; ++offset)
        if (this.AtEnd(start + offset) || this.At(start + offset) != text[offset])
          return false;

      return true;
    }

    /// <summary>
    /// A character constant or a string literal from its quote. One that the line or the file ends
    /// before its closing quote is, as clang lexes it, an unknown token to the end of the line, at
    /// which the parse fails; one that ends has clang's errors of its escapes and of its value.
    /// </summary>
    private void Quoted(int start, int quote, char delimiter, string prefix) {
      var at = quote + 1;
      var empty = true;
      var tooLarge = false;
      var issues = new List<CSyntaxException>();
      var largest = prefix switch { "u" => 0xFFFFL, "L" or "U" => 0xFFFFFFFFL, _ => 0xFFL };
      while (!this.AtEnd(at) && this.At(at) != delimiter && this.At(at) is not ('\n' or '\r')) {
        empty = false;
        if (this.At(at) != '\\') {
          tooLarge |= prefix switch { "" => this.At(at) >= '\u0080', "u" => char.IsHighSurrogate(this.At(at)), _ => false };
          ++at;
          continue;
        }

        var (next, value, kind) = this.Escape(at);
        var problem = kind switch {
          'e' => "\\x used with no following hex digits",
          'i' => "incomplete universal character name",
          'o' when value > largest => "octal escape sequence out of range",
          'x' when value > largest => "hex escape sequence out of range",
          'u' => UniversalCharacterProblem(value),
          _ => null
        };
        if (problem is not null)
          issues.Add(new(problem, this.PositionOf(at)));

        tooLarge |= kind == 'u' && prefix switch { "" => value >= 0x80, "u" => value > 0xFFFF, _ => false };
        at = next;
      }

      if (this.At(at) != delimiter || this.AtEnd(at)) {
        this._index = at;
        this.Add(CTokenKind.Unknown, this.Text(start, at), start, at);
        return;
      }

      ++at;
      if (delimiter == '\'' && empty)
        this._issues.Add(new("empty character constant", this.PositionOf(quote)));
      else if (delimiter == '\'' && tooLarge && issues.Count == 0)
        this._issues.Add(new("character too large for enclosing character literal type", this.PositionOf(start)));

      this._issues.AddRange(issues);
      this._index = at;
      this.Add(delimiter == '\'' ? CTokenKind.Character : CTokenKind.String, this.Text(start, at), start, at);
    }

    /// <summary>What clang refuses in a universal character name (§6.4.3 ¶2): a basic character but $, @ and `, a control character, a surrogate or more than Unicode has.</summary>
    private static string? UniversalCharacterProblem(long value) => value switch {
      < 0x20 or (>= 0x7F and < 0xA0) => "universal character name refers to a control character",
      < 0x7F when value is not (0x24 or 0x40 or 0x60) => $"character '{(char)value}' cannot be specified by a universal character name",
      (>= 0xD800 and <= 0xDFFF) or > 0x10FFFF => "invalid universal character",
      _ => null
    };

    /// <summary>
    /// An escape sequence from its backslash (§6.4.4.4): the index after it, its value, and its kind -
    /// <c>o</c>ctal, he<c>x</c>adecimal, <c>u</c>niversal, <c>s</c>imple, or the hexadecimal one without
    /// digits (<c>e</c>) and the universal one cut short (<c>i</c>) clang refuses.
    /// </summary>
    private (int Next, long Value, char Kind) Escape(int backslash) {
      var at = backslash + 1;
      var kind = this.At(at);
      if (this.AtEnd(at))
        return (at, 0, 's');

      if (kind is 'x' or 'u' or 'U') {
        var count = kind switch { 'u' => 4, 'U' => 8, _ => int.MaxValue };
        var digits = at + 1;
        var value = 0L;
        while (digits - at - 1 < count && Uri.IsHexDigit(this.At(digits)) && !this.AtEnd(digits)) {
          value = Math.Min(value * 16 + Convert.ToInt32(this.At(digits).ToString(), 16), long.MaxValue / 16);
          ++digits;
        }

        if (kind == 'x')
          return (digits, value, digits == at + 1 ? 'e' : 'x');

        return (digits, value, digits - at - 1 < count ? 'i' : 'u');
      }

      if (kind is >= '0' and <= '7') {
        var digits = at;
        var value = 0L;
        while (digits - at < 3 && this.At(digits) is >= '0' and <= '7' && !this.AtEnd(digits))
          value = value * 8 + this.At(digits++) - '0';

        return (digits, value, 'o');
      }

      return (at + 1, kind, 's');
    }

    // ---------------------------------------------------------------------------------------------
    // Constants

    /// <summary>
    /// A preprocessing number (§6.4.8) read as the constant it must be (§6.4.4.1, §6.4.4.2), with
    /// clang's errors at clang's places: a digit its base does not have, an exponent without digits,
    /// a suffix C does not have, an integer no type holds. A binary constant and a digit separator
    /// are C23, named.
    /// </summary>
    private void Number(int start) {
      var end = start;
      while (!this.AtEnd(end)) {
        var character = this.At(end);
        if (character is 'e' or 'E' or 'p' or 'P' && this.At(end + 1) is '+' or '-')
          end += 2;
        else if (IsIdentifierPart(character) && character < '\u0080' && character != '$' || character == '.')
          ++end;
        else if (character == '\'' && end > start && char.IsAsciiLetterOrDigit(this.At(end + 1))) {
          if (!this._issues.Exists(issue => issue.At == this.PositionOf(end)))
            this._issues.Add(new("a digit separator (C23)", this.PositionOf(end), outsideSubset: true));

          end += 2;
        } else
          break;
      }

      var text = this.Text(start, end);
      this._index = end;
      var digits = text.Replace("'", "", StringComparison.Ordinal);
      var isFloat = this.Classify(start, text, digits);
      this.Add(isFloat ? CTokenKind.Float : CTokenKind.Integer, text, start, end);
    }

    /// <summary>Checks a constant and says whether it is a floating one; an error is an issue at the offending character.</summary>
    private bool Classify(int start, string text, string digits) {
      if (digits.Length > 1 && digits[0] == '0' && digits[1] is 'b' or 'B') {
        this._issues.Add(new("a binary integer constant (C23)", this.PositionOf(start), outsideSubset: true));
        return false;
      }

      var hex = digits.Length > 1 && digits[0] == '0' && digits[1] is 'x' or 'X';
      var at = hex ? 2 : 0;
      var mantissa = at;
      while (at < digits.Length && (hex ? Uri.IsHexDigit(digits[at]) : char.IsAsciiDigit(digits[at])))
        ++at;

      var integerDigits = at - mantissa;
      var isFloat = false;
      if (at < digits.Length && digits[at] == '.') {
        isFloat = true;
        ++at;
        var fraction = at;
        while (at < digits.Length && (hex ? Uri.IsHexDigit(digits[at]) : char.IsAsciiDigit(digits[at])))
          ++at;

        if (hex && integerDigits == 0 && at == fraction) {
          this.Issue(start, text, at, "hexadecimal floating constant requires a significand");
          return true;
        }
      }

      if (at < digits.Length && (hex ? digits[at] is 'p' or 'P' : digits[at] is 'e' or 'E')) {
        isFloat = true;
        var exponent = at++;
        if (at < digits.Length && digits[at] is '+' or '-')
          ++at;

        if (at == digits.Length || !char.IsAsciiDigit(digits[at])) {
          this.Issue(start, text, exponent, "exponent has no digits");
          return true;
        }

        while (at < digits.Length && char.IsAsciiDigit(digits[at]))
          ++at;
      } else if (hex && isFloat) {
        this.Issue(start, text, at, "hexadecimal floating constant requires an exponent");
        return true;
      }

      if (hex && !isFloat && integerDigits == 0) {
        this.Issue(start, text, 1, $"invalid suffix '{digits[1..]}' on integer constant");
        return false;
      }

      var suffix = digits[at..];
      var imaginary = suffix.IndexOfAny(['i', 'I', 'j', 'J']);
      if (imaginary >= 0 && (isFloat ? IsFloatSuffix(suffix.Remove(imaginary, 1)) : IsIntegerSuffix(suffix.Remove(imaginary, 1)))) {
        this._issues.Add(new($"an imaginary constant '{text}' (GNU)", this.PositionOf(start), outsideSubset: true));
        return isFloat;
      }

      if (isFloat) {
        if (suffix is "q" or "Q")
          this._issues.Add(new($"a __float128 constant '{text}' (GNU)", this.PositionOf(start), outsideSubset: true));
        else if (!IsFloatSuffix(suffix))
          this.Issue(start, text, at, $"invalid suffix '{suffix}' on floating constant");

        return true;
      }

      if (!hex && suffix.Length > 0 && Uri.IsHexDigit(suffix[0])) {
        this.Issue(start, text, at, $"invalid digit '{suffix[0]}' in {(digits[0] == '0' ? "octal" : "decimal")} constant");
        return false;
      }

      if (!IsIntegerSuffix(suffix)) {
        this.Issue(start, text, at, $"invalid suffix '{suffix}' on integer constant");
        return false;
      }

      var body = digits[mantissa..at];
      if (!hex && body.Length > 1 && body[0] == '0') {
        var wrong = body.IndexOfAny(['8', '9']);
        if (wrong >= 0) {
          this.Issue(start, text, wrong, $"invalid digit '{body[wrong]}' in octal constant");
          return false;
        }
      }

      if (ValueOf(body, hex) > ulong.MaxValue)
        this._issues.Add(new("integer literal is too large to be represented in any integer type", this.PositionOf(start)));

      return false;
    }

    private static BigInteger ValueOf(string body, bool hex) {
      var radix = hex ? 16 : body.Length > 1 && body[0] == '0' ? 8 : 10;
      var value = BigInteger.Zero;
      foreach (var digit in body)
        value = value * radix + int.Parse(digit.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

      return value;
    }

    private static bool IsFloatSuffix(string suffix) => suffix is "" or "f" or "F" or "l" or "L";

    private static bool IsIntegerSuffix(string suffix) {
      var lower = suffix.ToLowerInvariant();
      if (suffix.Contains("lL", StringComparison.Ordinal) || suffix.Contains("Ll", StringComparison.Ordinal))
        return false;

      return lower is "" or "u" or "l" or "ll" or "ul" or "ull" or "lu" or "llu";
    }

    /// <summary>
    /// An error at a character of a constant, counted in its text without digit separators: in a
    /// constant with them the separator, outside the subset and before it, is what is reported.
    /// </summary>
    private void Issue(int start, string text, int offset, string reason)
      => this._issues.Add(new(reason, offset < text.Length ? this.PositionOf(start + offset) : this.EndOf(start + text.Length)));

  }

}
