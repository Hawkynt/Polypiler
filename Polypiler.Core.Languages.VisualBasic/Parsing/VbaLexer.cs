using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.VisualBasic.Parsing;

/// <summary>The kinds of the tokens of a classic Visual Basic module.</summary>
internal enum VbaTokenKind {

  /// <summary>A name or a keyword: keywords are names the parser asks for by their spelling.</summary>
  Name,

  /// <summary>An integer literal.</summary>
  Integer,

  /// <summary>A floating-point literal, or an integer one too large for 64 bits.</summary>
  Float,

  /// <summary>A string literal, its text without the quotes.</summary>
  String,

  /// <summary>An operator or a delimiter.</summary>
  Symbol,

  /// <summary>The end of a logical line.</summary>
  End,

  /// <summary>A date literal, <c>#1/2/2000#</c>.</summary>
  Date,

  /// <summary>The end of the module, after the end of its last line.</summary>
  Eof

}

/// <summary>A token of a classic Visual Basic module: its kind, its text, its line and what a literal or a name carries.</summary>
internal sealed class VbaToken : IToken<VbaTokenKind> {

  /// <summary>A token without a value.</summary>
  public VbaToken(VbaTokenKind kind, string text, int line, int column, int offset) {
    this.Kind = kind;
    this.Text = text;
    this.Line = line;
    this.Start = new(line, column, offset);
  }

  /// <inheritdoc />
  public VbaTokenKind Kind { get; }

  /// <inheritdoc />
  public string Text { get; }

  /// <summary>The 1-based line the token is on.</summary>
  public int Line { get; }

  /// <summary>The value of an integer literal.</summary>
  public long Integer { get; init; }

  /// <summary>The value of a floating-point or date literal.</summary>
  public double Float { get; init; }

  /// <summary>The type character after a name or a number, or empty.</summary>
  public string Suffix { get; init; } = "";

  /// <summary>The digits of an integer literal: as written in decimal, significant bits in hexadecimal or octal.</summary>
  public int Digits { get; init; }

  /// <summary>Whether an integer literal is hexadecimal or octal.</summary>
  public bool Radix { get; init; }

  /// <inheritdoc />
  public SourcePosition Start { get; }

  /// <inheritdoc />
  public SourcePosition End => this.Start with { Column = this.Start.Column + this.Text.Length, Offset = this.Start.Offset + this.Text.Length };

  /// <summary>Whether the token is a name or a symbol spelled as the word, without regard to case.</summary>
  public bool Is(string word) => this.Kind is VbaTokenKind.Name or VbaTokenKind.Symbol && string.Equals(this.Text, word, StringComparison.OrdinalIgnoreCase);

  /// <summary>The token as a message names it.</summary>
  public string Describe() => this.Kind is VbaTokenKind.End or VbaTokenKind.Eof ? "the end of the line" : this.Text;

}

/// <summary>A syntax error of the source: its line and what is wrong.</summary>
internal sealed class VbaSyntaxException(int line, string message) : Exception(message) {

  public int Line { get; } = line;

}

/// <summary>A construct the grammar has but the frontend does not import, found where the parser cannot skip it: its line and name.</summary>
internal sealed class VbaUnsupportedException(int line, string construct) : Exception(construct) {

  public int Line { get; } = line;

  public string Construct { get; } = construct;

}

/// <summary>
/// The lexer of a classic Visual Basic module, written from [MS-VBAL] section 3: keywords without regard
/// to case, the line continuation <c> _</c>, <c>:</c> between statements, comments with <c>'</c> and
/// <c>Rem</c>, the type characters of names and literals, hexadecimal (<c>&amp;H</c>) and octal
/// (<c>&amp;O</c>) literals and date literals. It reads the whole module before the parser starts, so
/// that a lexical error anywhere comes before every syntax error; the token after the last line is
/// <see cref="VbaTokenKind.Eof"/>.
/// </summary>
internal static class VbaLexer {

  /// <summary>
  /// A date literal ([MS-VBAL] §3.3.3): <c>#m/d/yyyy#</c> or <c>#yyyy-mm-dd#</c>, each with an optional
  /// time <c>h:mm[:ss] [AM|PM]</c>, or a time alone; a year of two digits is 2000-2029 or 1930-1999.
  /// </summary>
  private static readonly Regex _date = new(
    @"\G#\s*(?:(?:(?<m>\d{1,2})/(?<d>\d{1,2})/(?<y>\d{1,4})|(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2}))\s*)?(?:(?<h>\d{1,2}):(?<n>\d{1,2})(?::(?<s>\d{1,2}))?\s*(?<p>[AaPp][Mm])?\s*)?#",
    RegexOptions.CultureInvariant);

  /// <summary>Reads the tokens of a module.</summary>
  /// <param name="source">The text of the module.</param>
  /// <param name="longLong">Whether <c>^</c> is the type character of <c>LongLong</c> (VBA 7 on a 64-bit host): elsewhere it is only the power operator.</param>
  /// <exception cref="VbaSyntaxException">The text has a character or a literal the language does not have.</exception>
  public static List<VbaToken> Tokenize(string source, bool longLong) {
    var tokens = new List<VbaToken>();
    var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
    var offset = 0;
    for (var index = 0; index < lines.Length; ++index) {
      var number = index + 1;
      var line = lines[index];
      var at = 0;
      var continued = false;
      VbaToken Make(VbaTokenKind kind, string text, int start) => new(kind, text, number, start + 1, offset + start);
      while (at < line.Length) {
        var c = line[at];
        if (c is ' ' or '\t') {
          ++at;
          continue;
        }

        if (c == '\'')
          break;

        if (c == '_' && line[(at + 1)..].Trim().Length == 0 && (at == 0 || line[at - 1] is ' ' or '\t')) {
          continued = true;
          break;
        }

        if (char.IsAsciiLetter(c)) {
          var start = at;
          while (at < line.Length && (char.IsAsciiLetterOrDigit(line[at]) || line[at] == '_'))
            ++at;
          var word = line[start..at];
          if (string.Equals(word, "Rem", StringComparison.OrdinalIgnoreCase) && (at >= line.Length || line[at] is ' ' or '\t'))
            break;

          var suffix = at < line.Length && IsTypeCharacter(line[at], longLong) && !(at + 1 < line.Length && char.IsAsciiLetterOrDigit(line[at + 1]) && line[at] is '!' or '&')
            ? line[at++].ToString() : "";
          tokens.Add(new(VbaTokenKind.Name, word, number, start + 1, offset + start) { Suffix = suffix });
          continue;
        }

        if (c == '#' && DateLiteral(line, at, number) is { } date) {
          tokens.Add(new(VbaTokenKind.Date, line.Substring(at, date.Length), number, at + 1, offset + at) { Float = date.Value });
          at += date.Length;
          continue;
        }

        if (char.IsAsciiDigit(c) || c == '.' && at + 1 < line.Length && char.IsAsciiDigit(line[at + 1])) {
          tokens.Add(Number(line, ref at, number, offset, longLong));
          continue;
        }

        if (c == '&' && at + 1 < line.Length && line[at + 1] is 'H' or 'h' or 'O' or 'o') {
          var first = at;
          var hex = line[at + 1] is 'H' or 'h';
          at += 2;
          var start = at;
          while (at < line.Length && (hex ? char.IsAsciiHexDigit(line[at]) : line[at] is >= '0' and <= '7'))
            ++at;
          if (at == start)
            throw new VbaSyntaxException(number, "a hexadecimal or octal literal has no digits");

          var digits = line[start..at];
          var suffix = at < line.Length && (line[at] is '%' or '&' || line[at] == '^' && longLong) ? line[at++].ToString() : "";
          ulong value;
          try {
            value = hex ? ulong.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) : Convert.ToUInt64(digits, 8);
          } catch (OverflowException) {
            throw new VbaSyntaxException(number, $"the literal &{(hex ? 'H' : 'O')}{digits} does not fit 64 bits");
          }

          tokens.Add(new(VbaTokenKind.Integer, "&" + digits, number, first + 1, offset + first) {
            Integer = (long)value, Suffix = suffix, Digits = 64 - (int)ulong.LeadingZeroCount(value), Radix = true
          });
          continue;
        }

        if (c == '"') {
          var first = at;
          var text = new StringBuilder();
          ++at;
          while (true) {
            if (at >= line.Length)
              throw new VbaSyntaxException(number, "a string is not closed on its line");
            if (line[at] == '"') {
              if (at + 1 < line.Length && line[at + 1] == '"') {
                text.Append('"');
                at += 2;
                continue;
              }

              ++at;
              break;
            }

            text.Append(line[at++]);
          }

          tokens.Add(Make(VbaTokenKind.String, text.ToString(), first));
          continue;
        }

        var two = at + 1 < line.Length ? line.Substring(at, 2) : "";
        if (two is "<>" or "<=" or ">=" or "=<" or "=>" or "><") {
          tokens.Add(Make(VbaTokenKind.Symbol, two switch { "=<" => "<=", "=>" => ">=", "><" => "<>", _ => two }, at));
          at += 2;
          continue;
        }

        if ("()=<>+-*/\\^&,.:;#".Contains(c, StringComparison.Ordinal)) {
          tokens.Add(Make(VbaTokenKind.Symbol, c.ToString(), at));
          ++at;
          continue;
        }

        throw new VbaSyntaxException(number, $"unexpected character '{c}'");
      }

      if (!continued)
        tokens.Add(Make(VbaTokenKind.End, "", line.Length));
      offset += line.Length + 1;
    }

    tokens.Add(new(VbaTokenKind.Eof, "", lines.Length, lines[^1].Length + 1, offset - 1));
    return tokens;
  }

  /// <summary>Whether a character after a name declares its type: <c>%</c> <c>&amp;</c> <c>!</c> <c>#</c> <c>$</c> <c>@</c>, and <c>^</c> where there is <c>LongLong</c>.</summary>
  private static bool IsTypeCharacter(char c, bool longLong) => c is '%' or '&' or '!' or '#' or '$' or '@' || c == '^' && longLong;

  /// <summary>The value of a date literal at a position of a line, or <see langword="null"/> where none starts there.</summary>
  private static (double Value, int Length)? DateLiteral(string line, int at, int number) {
    var match = _date.Match(line, at);
    if (!match.Success || (!match.Groups["y"].Success && !match.Groups["h"].Success))
      return null;

    int Part(string name, int otherwise) => match.Groups[name].Success ? int.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture) : otherwise;
    var year = Part("y", 1899);
    if (match.Groups["y"].Success && match.Groups["y"].Value.Length <= 2)
      year += year < 30 ? 2000 : 1900;
    var (month, day) = (Part("m", 12), Part("d", 30));
    var (hour, minute, second) = (Part("h", 0), Part("n", 0), Part("s", 0));
    if (match.Groups["p"].Success) {
      if (hour is < 1 or > 12)
        throw new VbaSyntaxException(number, $"the date literal {match.Value} has no hour of the 12-hour clock");
      hour = hour % 12 + (char.ToUpperInvariant(match.Groups["p"].Value[0]) == 'P' ? 12 : 0);
    }

    if (year is < 100 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
      throw new VbaSyntaxException(number, $"the date literal {match.Value} names no date");

    var days = (new DateTime(year, month, day) - new DateTime(1899, 12, 30)).Days;
    var time = (hour * 3600 + minute * 60 + second) / 86400.0;
    return (days < 0 ? days - time : days + time, match.Length);
  }

  private static VbaToken Number(string line, ref int at, int number, int offset, bool longLong) {
    var start = at;
    while (at < line.Length && char.IsAsciiDigit(line[at]))
      ++at;

    var isFloat = false;
    if (at < line.Length && line[at] == '.') {
      isFloat = true;
      ++at;
      while (at < line.Length && char.IsAsciiDigit(line[at]))
        ++at;
    }

    // An exponent has a digit, after its sign if it has one: "1e+" is the number 1, the name e and the operator +, as "1e" is.
    if (at < line.Length && line[at] is 'E' or 'e' or 'D' or 'd' && at + 1 < line.Length
        && (char.IsAsciiDigit(line[at + 1]) || line[at + 1] is '+' or '-' && at + 2 < line.Length && char.IsAsciiDigit(line[at + 2]))) {
      isFloat = true;
      ++at;
      if (line[at] is '+' or '-')
        ++at;
      while (at < line.Length && char.IsAsciiDigit(line[at]))
        ++at;
    }

    var digits = line[start..at].Replace('D', 'E').Replace('d', 'E');
    var suffix = at < line.Length && IsTypeCharacter(line[at], longLong) && line[at] != '$' ? line[at++].ToString() : "";
    if (isFloat || suffix is "#" or "!" or "@" || !long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var integer))
      return new(VbaTokenKind.Float, digits, number, start + 1, offset + start) { Float = double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture), Suffix = suffix };

    return new(VbaTokenKind.Integer, digits, number, start + 1, offset + start) { Integer = integer, Suffix = suffix, Digits = digits.Length };
  }

}

/// <summary>The tokens of a module, read by the lexer beforehand, as the generated parser asks for them; the last one, <see cref="VbaTokenKind.Eof"/>, again and again.</summary>
internal sealed class VbaTokenSource(List<VbaToken> tokens) : ITokenSource<VbaToken> {

  private int _next;

  /// <inheritdoc />
  public VbaToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

}
