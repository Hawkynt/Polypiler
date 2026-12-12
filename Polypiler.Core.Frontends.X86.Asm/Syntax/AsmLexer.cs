using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.X86.Asm.Syntax;

/// <summary>
/// The line-aware lexer of x86 assembler text (NASM manual, chapter 3, "The NASM Language"). A line
/// whose last character is a backslash continues on the next one, before a comment is stripped, as
/// NASM joins them; every token keeps its own place and the first line of its logical line, where
/// NASM reports an error of it. <c>;</c> starts a comment, <c>%</c> at the start of a line a
/// preprocessor directive. A listing (<c>nasm -l</c>) is read by its columns: the line number, the
/// address and the machine bytes are tokens of their own, a continuation line of the bytes is joined
/// to its line, and the source column is lexed as a source line.
/// </summary>
public sealed class AsmLexer {

  /// <summary>The column at which the source text of a listing line starts, counted from 0.</summary>
  public const int ListingSourceColumn = 40;

  /// <summary>The column after the machine bytes of a listing line and their continuation mark: 18 characters of bytes and the <c>-</c>.</summary>
  private const int BytesEnd = 35;

  private const string Operators = "+-*/%|^&~!()[],:=<>{}";

  private readonly string _text;
  private readonly List<AsmToken> _tokens = [];
  private int _index;
  private int _line = 1;
  private int _column = 1;
  private int _logicalLine = 1;
  private bool _lineStart = true;

  private AsmLexer(string text) => this._text = text;

  /// <summary>The tokens of a source file, ending with <see cref="AsmTokenKind.End"/>; every logical line ends with <see cref="AsmTokenKind.Eol"/>.</summary>
  /// <param name="text">The source.</param>
  /// <returns>The tokens.</returns>
  public static List<AsmToken> Source(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var lexer = new AsmLexer(text);
    lexer.Scan(text.Length, newlines: true);
    lexer.Finish();
    return lexer._tokens;
  }

  /// <summary>The tokens of a NASM listing, ending with <see cref="AsmTokenKind.End"/>: per listing line its columns, the tokens of its source and <see cref="AsmTokenKind.Eol"/>.</summary>
  /// <param name="text">The listing.</param>
  /// <returns>The tokens.</returns>
  public static List<AsmToken> Listing(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var lexer = new AsmLexer(text);
    lexer.ScanListing();
    lexer.Finish();
    return lexer._tokens;
  }

  private void Finish() {
    if (this._tokens.Count > 0 && this._tokens[^1].Kind != AsmTokenKind.Eol)
      this.Add(AsmTokenKind.Eol, "", this.Here, this.Here);

    this.Add(AsmTokenKind.End, "", this.Here, this.Here);
  }

  private SourcePosition Here => new(this._line, this._column, this._index);

  private void Add(AsmTokenKind kind, string text, SourcePosition start, SourcePosition end) {
    this._tokens.Add(new AsmToken(kind, text, start, end, this._logicalLine));
    this._lineStart = kind == AsmTokenKind.Eol;
  }

  private char At(int index) => index < this._text.Length ? this._text[index] : '\0';

  private void Advance(int count = 1) {
    this._index += count;
    this._column += count;
  }

  /// <summary>Whether a backslash ending the physical line stands at the position: <c>\</c> then a line break or the end.</summary>
  private bool AtContinuation(int end)
    => this.At(this._index) == '\\' && (this._index + 1 >= end || this.At(this._index + 1) == '\n' || (this.At(this._index + 1) == '\r' && this.At(this._index + 2) == '\n'));

  /// <summary>Steps over a continuation, the backslash and its line break, onto the next physical line.</summary>
  private void Continue() {
    this._index += this.At(this._index + 1) == '\r' ? 3 : 2;
    this._line++;
    this._column = 1;
  }

  private void Scan(int end, bool newlines) {
    while (this._index < end) {
      var c = this._text[this._index];
      if (newlines && this.AtContinuation(end)) {
        this.Continue();
      } else if (c == '\n' || (c == '\r' && this.At(this._index + 1) == '\n')) {
        var start = this.Here;
        this.Add(AsmTokenKind.Eol, "", start, start);
        this._index += c == '\r' ? 2 : 1;
        this._line++;
        this._column = 1;
        this._logicalLine = this._line;
      } else if (c is ' ' or '\t' or '\r' or '\f' or '\v') {
        this.Advance();
      } else if (c == ';') {
        this.SkipComment(end, newlines);
      } else if (c == '%' && this._lineStart) {
        this.Read(AsmTokenKind.Preprocessor, this._index + 1 + this.Run(this._index + 1, end, static ch => ch == '%' || IsNameCharacter(ch)));
      } else if (c is '\'' or '"' or '`') {
        this.ReadString(c, end);
      } else if (IsDigit(c) || (c == '$' && IsDigit(this.At(this._index + 1)))) {
        this.Read(AsmTokenKind.Number, this._index + 1 + this.Run(this._index + 1, end, static ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.'));
      } else if (IsNameStart(c) || (c == '$' && IsNameStart(this.At(this._index + 1)))) {
        this.Read(AsmTokenKind.Name, this._index + 1 + this.Run(this._index + 1, end, IsNameCharacter));
      } else if (c == '$') {
        this.Read(AsmTokenKind.Operator, this.At(this._index + 1) == '$' ? this._index + 2 : this._index + 1);
      } else if (Operators.Contains(c, StringComparison.Ordinal)) {
        var next = this.At(this._index + 1);
        var pair = (c == next && c is '<' or '>' or '/' or '%') ? 2 : 1;
        this.Read(AsmTokenKind.Operator, this._index + pair);
      } else {
        var start = this.Here;
        this.Advance();
        this.Add(AsmTokenKind.Error, $"unexpected character '{c}'", start, this.Here);
      }
    }
  }

  private int Run(int from, int end, Func<char, bool> accepts) {
    var index = from;
    while (index < end && accepts(this._text[index]))
      index++;

    return index - from;
  }

  private void Read(AsmTokenKind kind, int to) {
    var start = this.Here;
    var text = this._text[this._index..to];
    this.Advance(to - this._index);
    this.Add(kind, text, start, this.Here);
  }

  private void SkipComment(int end, bool newlines) {
    while (this._index < end) {
      if (newlines && this.AtContinuation(end)) {
        this.Continue();
        continue;
      }

      var c = this._text[this._index];
      if (c == '\n' || (c == '\r' && this.At(this._index + 1) == '\n'))
        return;

      this.Advance();
    }
  }

  private void ReadString(char quote, int end) {
    var start = this.Here;
    var index = this._index + 1;
    while (index < end && this._text[index] != quote && this._text[index] != '\n') {
      if (quote == '`' && this._text[index] == '\\' && index + 1 < end && this._text[index + 1] != '\n')
        index++;

      index++;
    }

    if (index >= end || this._text[index] != quote) {
      this.Advance(index - this._index);
      this.Add(AsmTokenKind.Error, "unterminated string", start, this.Here);
      return;
    }

    this.Read(AsmTokenKind.String, index + 1);
  }

  // ---------------------------------------------------------------------------------------------
  // Listings

  /// <summary>
  /// Reads a listing line by line. NASM writes the line number right-aligned in six columns, the
  /// address in eight hexadecimal digits from column 7, the machine bytes from column 16 followed by
  /// a <c>-</c> where they continue on the next line, a macro level such as <c>&lt;1&gt;</c> from
  /// column 35, and the source from column 40; a
  /// warning line carries asterisks in the bytes column and is not part of the program.
  /// </summary>
  private void ScanListing() {
    var pendingBytes = (AsmToken?)null;
    var pendingContinues = false;
    var pendingNumber = "";
    while (this._index < this._text.Length) {
      var lineEnd = this._text.IndexOf('\n', this._index);
      var next = lineEnd < 0 ? this._text.Length : lineEnd + 1;
      var end = lineEnd < 0 ? this._text.Length : lineEnd > this._index && this._text[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
      var line = this._text[this._index..end];
      this._logicalLine = this._line;
      var number = line.Length >= 6 ? line[..6].Trim() : "";
      var bytesColumn = Column(line, 16, BytesEnd).Trim();
      var continues = bytesColumn.EndsWith('-');
      bytesColumn = bytesColumn.TrimEnd('-');
      if (line.Trim().Length == 0 || bytesColumn.StartsWith('*')) {
        // a blank line or NASM's warning
      } else if (pendingContinues && number == pendingNumber && Column(line, ListingSourceColumn, line.Length).Trim().Length == 0) {
        var joined = pendingBytes! with { Text = pendingBytes.Text + bytesColumn, End = new(this._line, 17 + bytesColumn.Length, this._index + 16 + bytesColumn.Length) };
        this._tokens[this._tokens.IndexOf(pendingBytes)] = joined;
        pendingBytes = joined;
        pendingContinues = continues;
      } else {
        (pendingBytes, pendingNumber) = this.ListingLine(line, number, bytesColumn);
        pendingContinues = continues;
      }

      this._index = next;
      this._line++;
      this._column = 1;
    }
  }

  private (AsmToken? Bytes, string Number) ListingLine(string line, string number, string bytesColumn) {
    var origin = this._index;
    if (number.Length == 0 || !number.All(IsDigit)) {
      this.Add(AsmTokenKind.Error, "not a NASM listing line", this.Here, this.Here);
      this.Add(AsmTokenKind.Eol, "", this.Here, this.Here);
      return (null, "");
    }

    this.Column(origin, 6 - number.Length, number.Length, AsmTokenKind.LineNumber);
    var address = Column(line, 7, 15).Trim();
    if (address.Length > 0)
      this.Column(origin, 7, address.Length, AsmTokenKind.Address);

    var bytes = (AsmToken?)null;
    if (bytesColumn.Length > 0) {
      this.Column(origin, 16, bytesColumn.Length, AsmTokenKind.Bytes);
      bytes = this._tokens[^1];
    }

    var markerColumn = Column(line, BytesEnd, ListingSourceColumn);
    var marker = markerColumn.Trim();
    if (marker.Length > 0)
      this.Column(origin, BytesEnd + markerColumn.IndexOf(marker, StringComparison.Ordinal), marker.Length, AsmTokenKind.Preprocessor);

    if (line.Length > ListingSourceColumn) {
      this._index = origin + ListingSourceColumn;
      this._column = ListingSourceColumn + 1;
      this._lineStart = true;
      this.Scan(origin + line.Length, newlines: false);
    }

    this._column = line.Length + 1;
    this._index = origin + line.Length;
    this.Add(AsmTokenKind.Eol, "", this.Here, this.Here);
    return (bytes, number);
  }

  private void Column(int origin, int column, int length, AsmTokenKind kind) {
    var start = new SourcePosition(this._line, column + 1, origin + column);
    var end = new SourcePosition(this._line, column + 1 + length, origin + column + length);
    this.Add(kind, this._text.Substring(origin + column, length), start, end);
  }

  private static string Column(string line, int from, int to) => from >= line.Length ? "" : line[from..Math.Min(to, line.Length)];


  // ---------------------------------------------------------------------------------------------
  // Characters (NASM manual 3.1: the characters of an identifier)

  /// <summary>Whether a character is a decimal digit.</summary>
  public static bool IsDigit(char c) => c is >= '0' and <= '9';

  /// <summary>Whether an identifier may start with a character: a letter, <c>.</c>, <c>_</c> or <c>?</c>.</summary>
  public static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c is '.' or '_' or '?';

  /// <summary>Whether an identifier may continue with a character: a letter, a digit, <c>_ $ # @ ~ . ?</c>.</summary>
  public static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' or '#' or '@' or '~' or '.' or '?';

}
