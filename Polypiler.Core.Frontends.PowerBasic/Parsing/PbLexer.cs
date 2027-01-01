using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.PowerBasic.Parsing;

/// <summary>An <c>$INCLUDE</c> whose file the resolver does not find: where it stands and the name it gives.</summary>
internal sealed class PbIncludeException(string file, int line, string name) : Exception(name) {

  public string File { get; } = file;

  public int Line { get; } = line;

}

/// <summary>
/// The lexer of a PowerBASIC 3.5 source, written from PB-Compiler's <c>Syntax/Lexer.cs</c> and
/// <c>Preprocessor.cs</c> (LGPL-3.0-or-later): names with their type suffixes (<c>%</c> <c>&amp;</c>
/// <c>&amp;&amp;</c> <c>?</c> <c>??</c> <c>???</c> <c>!</c> <c>#</c> <c>##</c> <c>$</c> <c>@</c>
/// <c>@@</c>), equates (<c>%NAME</c>), <c>&amp;H</c>/<c>&amp;O</c>/<c>&amp;B</c> literals, comments with
/// <c>'</c> and <c>REM</c>, the line continuation <c>_</c>, metastatements (<c>$NAME</c>) and inline
/// assembler (<c>!</c>) at the start of a statement, and the raw items of <c>DATA</c>. It also does what
/// the compiler's preprocessor does before the parser sees a line: <c>$INCLUDE</c> splices the file the
/// resolver gives, <c>$IF</c>/<c>$ELSEIF</c>/<c>$ELSE</c>/<c>$ENDIF</c> keep the lines of the branch
/// whose equate expression is not zero, and <c>NEXT i, j</c> becomes <c>NEXT i : NEXT j</c>.
/// </summary>
internal sealed class PbLexer {

  /// <summary>The deepest nesting of <c>$INCLUDE</c>, past which a file is taken to include itself.</summary>
  private const int MaxIncludeDepth = 16;

  private readonly Func<string, string?> _include;
  private readonly List<PbToken> _tokens = [];
  private readonly Dictionary<string, long> _equates = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The branches of the <c>$IF</c>s open: whether the lines are kept, and whether a branch of the <c>$IF</c> was already taken.</summary>
  private readonly Stack<(bool Active, bool Taken)> _conditions = new();

  private PbLexer(Func<string, string?> include) => this._include = include;

  /// <summary>Reads the tokens of a source and of the files it includes.</summary>
  /// <param name="file">The name of the source, which its tokens carry.</param>
  /// <param name="source">The text.</param>
  /// <param name="include">The text of an included file by the name <c>$INCLUDE</c> gives, or <see langword="null"/> where there is none.</param>
  /// <exception cref="PbSyntaxException">The text has a character, a literal or a metastatement the language does not have.</exception>
  /// <exception cref="PbIncludeException">An included file is not found.</exception>
  public static List<PbToken> Tokenize(string file, string source, Func<string, string?> include) {
    var lexer = new PbLexer(include);
    lexer.Source(file, source, 0);
    if (lexer._conditions.Count > 0)
      throw new PbSyntaxException(file, source.Count(c => c == '\n') + 1, "$IF has no $ENDIF");

    var last = lexer._tokens.LastOrDefault();
    lexer._tokens.Add(new(PbTokenKind.Eof, "", file, last?.Line ?? 1, 1, last?.Start.Offset ?? 0));
    return lexer._tokens;
  }

  private void Source(string file, string source, int depth) {
    var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
    var offset = 0;
    var logical = new StringBuilder();
    var first = 0;
    for (var index = 0; index < lines.Length; ++index) {
      var text = lines[index].TrimEnd('\x1A');
      if (logical.Length == 0)
        first = index;
      if (Continued(text, out var head)) {
        logical.Append(head).Append(' ');
        offset += lines[index].Length + 1;
        continue;
      }

      logical.Append(text);
      this.Line(file, first + 1, logical.ToString(), offset, depth);
      logical.Clear();
      offset += lines[index].Length + 1;
    }
  }

  /// <summary>Whether a line ends with the continuation <c>_</c> outside a string and a comment, and its text before it.</summary>
  private static bool Continued(string line, out string head) {
    head = line;
    var trimmed = line.TrimEnd();
    if (!trimmed.EndsWith('_'))
      return false;

    var mark = trimmed.Length - 1;
    if (mark > 0 && !(trimmed[mark - 1] is ' ' or '\t'))
      return false;

    var quoted = false;
    for (var at = 0; at < mark; ++at) {
      if (trimmed[at] == '"')
        quoted = !quoted;
      else if (!quoted && trimmed[at] == '\'')
        return false;
    }

    head = trimmed[..mark];
    return !quoted;
  }

  private void Line(string file, int number, string line, int offset, int depth) {
    var tokens = Lex(file, number, line, offset);
    if (tokens.Count == 0)
      return;

    if (tokens[0] is { Kind: PbTokenKind.Meta } meta && this.Conditional(file, number, meta, tokens))
      return;
    if (this._conditions.Any(condition => !condition.Active))
      return;

    if (tokens[0] is { Kind: PbTokenKind.Meta, Text: "INCLUDE" } include) {
      this.Include(file, number, include.Rest, depth);
      return;
    }

    if (tokens[0] is { Kind: PbTokenKind.Meta, Text: "LINK" } link && this.Link(file, number, link.Rest, depth))
      return;

    if (tokens is [{ Kind: PbTokenKind.Equate } equate, { Kind: PbTokenKind.Symbol, Text: "=" }, .. var value] && new PbConstantReader(value, this._equates).TryRead(out var folded))
      this._equates[equate.Text] = folded;

    this._tokens.AddRange(SplitNext(tokens));
    var end = tokens[^1];
    this._tokens.Add(new(PbTokenKind.End, "", file, number, end.Start.Column + end.Text.Length, end.Start.Offset + end.Text.Length));
  }

  /// <summary>Handles a line of <c>$IF</c>, <c>$ELSEIF</c>, <c>$ELSE</c> or <c>$ENDIF</c>; <see langword="false"/> for any other metastatement.</summary>
  private bool Conditional(string file, int number, PbToken meta, List<PbToken> tokens) {
    bool Outer() => this._conditions.All(condition => condition.Active);
    long Value() {
      var expression = Lex(file, number, meta.Rest, meta.Start.Offset);
      return new PbConstantReader(expression, this._equates).TryRead(out var value)
        ? value
        : throw new PbSyntaxException(file, number, $"${meta.Text} needs a constant expression of equates");
    }

    switch (meta.Text) {
      case "IF":
        var taken = Outer() && Value() != 0;
        this._conditions.Push((taken, taken));
        return true;
      case "ELSEIF":
        var (_, before) = this._conditions.Count > 0 ? this._conditions.Pop() : throw new PbSyntaxException(file, number, "$ELSEIF without $IF");
        var now = !before && Outer() && Value() != 0;
        this._conditions.Push((now, before || now));
        return true;
      case "ELSE":
        var (_, done) = this._conditions.Count > 0 ? this._conditions.Pop() : throw new PbSyntaxException(file, number, "$ELSE without $IF");
        this._conditions.Push((!done && Outer(), true));
        return true;
      case "ENDIF":
        if (this._conditions.Count == 0)
          throw new PbSyntaxException(file, number, "$ENDIF without $IF");
        this._conditions.Pop();
        return true;
      default:
        return false;
    }
  }

  /// <summary>The file name of <c>$INCLUDE</c> or <c>$LINK</c>, without its quotes.</summary>
  private static string FileName(string rest) {
    var name = rest.Trim();
    return name.Length >= 2 && name[0] == '"' ? name[1..(name.IndexOf('"', 1) is var close and > 0 ? close : name.Length)] : name;
  }

  /// <summary>
  /// <c>$LINK "unit.PBU"</c>: the unit is compiled from <c>unit.BAS</c> with <c>$COMPILE UNIT</c>, so where that
  /// source stands beside it, it is read in place of the line, its procedures the program's own;
  /// <see langword="false"/> for an object file or a unit without its source, which the lowering refuses.
  /// </summary>
  private bool Link(string file, int number, string rest, int depth) {
    var name = FileName(rest);
    if (!name.EndsWith(".PBU", StringComparison.OrdinalIgnoreCase))
      return false;
    var source = name[..^4] + ".BAS";
    if (this._include(source) is not { } text)
      return false;
    if (depth >= MaxIncludeDepth)
      throw new PbSyntaxException(file, number, $"$LINK \"{name}\" nests deeper than {MaxIncludeDepth} files");
    this.Source(source, text, depth + 1);
    return true;
  }

  private void Include(string file, int number, string rest, int depth) {
    var name = FileName(rest);
    if (depth >= MaxIncludeDepth)
      throw new PbSyntaxException(file, number, $"$INCLUDE \"{name}\" nests deeper than {MaxIncludeDepth} files");

    var text = this._include(name) ?? throw new PbIncludeException(file, number, name);
    this.Source(name, text, depth + 1);
  }

  /// <summary><c>NEXT i, j</c> as <c>NEXT i : NEXT j</c>, so that each <c>NEXT</c> closes one loop.</summary>
  private static IEnumerable<PbToken> SplitNext(List<PbToken> tokens) {
    for (var index = 0; index < tokens.Count; ++index) {
      var token = tokens[index];
      if (token.Kind == PbTokenKind.Symbol && token.Text == "," && index >= 2 && tokens[index - 1].Kind == PbTokenKind.Name && tokens[index - 2].Is("NEXT")
          && index + 1 < tokens.Count && tokens[index + 1].Kind == PbTokenKind.Name) {
        yield return new(PbTokenKind.Symbol, ":", token.File, token.Line, token.Start.Column, token.Start.Offset);
        yield return new(PbTokenKind.Name, "NEXT", token.File, token.Line, token.Start.Column, token.Start.Offset);
        continue;
      }

      yield return token;
    }
  }

  /// <summary>Reads the tokens of one logical line, without its end.</summary>
  internal static List<PbToken> Lex(string file, int number, string line, int offset) {
    var tokens = new List<PbToken>();
    var at = 0;
    var statementStart = true;
    PbToken Make(PbTokenKind kind, string text, int start) => new(kind, text, file, number, start + 1, offset + start) { LineStart = tokens.Count == 0 };
    while (at < line.Length) {
      var c = line[at];
      if (c is ' ' or '\t' or '\x1A') {
        ++at;
        continue;
      }

      if (c == '\'')
        break;

      var atStart = statementStart;
      statementStart = false;
      if (c == '$' && atStart && at + 1 < line.Length && char.IsAsciiLetter(line[at + 1])) {
        var start = at++;
        while (at < line.Length && IsPart(line[at]))
          ++at;
        tokens.Add(Make(PbTokenKind.Meta, line[(start + 1)..at].ToUpperInvariant(), start) with { Rest = WithoutComment(line[at..]).Trim() });
        break;
      }

      if (c == '!' && atStart) {
        tokens.Add(Make(PbTokenKind.Asm, "!", at) with { Rest = WithoutComment(line[(at + 1)..]).Trim() });
        break;
      }

      if (c == '%' && at + 1 < line.Length && char.IsAsciiLetter(line[at + 1])) {
        var start = at++;
        while (at < line.Length && IsPart(line[at]))
          ++at;
        tokens.Add(Make(PbTokenKind.Equate, line[start..at], start));
        continue;
      }

      if (char.IsAsciiLetter(c)) {
        var start = at;
        while (at < line.Length && IsPart(line[at]))
          ++at;
        var word = line[start..at];
        if (string.Equals(word, "REM", StringComparison.OrdinalIgnoreCase) && atStart)
          break;

        // ASM is a reserved word: an instruction follows it as it follows !
        if (string.Equals(word, "ASM", StringComparison.OrdinalIgnoreCase) && atStart && line[at..].TrimStart(' ', '\t') is [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ..] && line[at] is ' ' or '\t') {
          tokens.Add(Make(PbTokenKind.Asm, word, start) with { Rest = WithoutComment(line[at..]).Trim() });
          break;
        }

        if (string.Equals(word, "DATA", StringComparison.OrdinalIgnoreCase) && atStart && (at >= line.Length || line[at] is ' ' or '\t')) {
          tokens.Add(Make(PbTokenKind.Data, word, start) with { Rest = DataText(line[at..]) });
          break;
        }

        // PRINT#1 is PRINT #1: after the statements of the files a '#' is the file number's, not a suffix.
        var suffix = at < line.Length && line[at] == '#' && _fileStatements.Contains(word) ? "" : Suffix(line, ref at);
        tokens.Add(Make(PbTokenKind.Name, word, start) with { Suffix = suffix, GluedCoalesce = suffix is "??" or "???" && GluedValue(line, at) });
        continue;
      }

      if (char.IsAsciiDigit(c) || c == '.' && at + 1 < line.Length && char.IsAsciiDigit(line[at + 1])) {
        tokens.Add(Number(line, ref at, Make));
        // A line number starts the line's statement: DATA after it is read raw.
        statementStart = tokens.Count == 1;
        continue;
      }

      if (c == '&' && Radix(line, at) is { } radix) {
        var start = at;
        at += radix.Length;
        var suffix = Suffix(line, ref at);
        tokens.Add(Make(PbTokenKind.Integer, line[start..(start + radix.Length)], start) with { Integer = radix.Value, Radix = true, Digits = radix.Bits, Suffix = suffix });
        continue;
      }

      if (c == '"') {
        var start = at++;
        var close = line.IndexOf('"', at);
        var text = close < 0 ? line[at..] : line[at..close];
        at = close < 0 ? line.Length : close + 1;
        tokens.Add(Make(PbTokenKind.String, text, start));
        continue;
      }

      // pb36's shift, rotate and compound assignment operators (#4233), longest first; none of them is pb35,
      // so the parser refuses them there. A '&' glued to a name is its suffix and never gets here.
      if (_operators.FirstOrDefault(op => string.CompareOrdinal(line, at, op, 0, op.Length) == 0) is { } multi) {
        tokens.Add(Make(PbTokenKind.Symbol, multi, at));
        at += multi.Length;
        continue;
      }

      var two = at + 1 < line.Length ? line.Substring(at, 2) : "";
      if (two is "<>" or "<=" or ">=" or "=<" or "=>" or "><") {
        tokens.Add(Make(PbTokenKind.Symbol, two switch { "=<" => "<=", "=>" => ">=", "><" => "<>", _ => two }, at));
        at += 2;
        continue;
      }

      if (c is '<' or '>') {
        var next = at + 1;
        while (next < line.Length && line[next] is ' ' or '\t')
          ++next;
        if (next > at + 1 && next < line.Length && (line[next] == '=' || (c == '<' && line[next] == '>'))) {
          tokens.Add(Make(PbTokenKind.Symbol, line[next] == '=' ? c + "=" : "<>", at));
          at = next + 1;
          continue;
        }
      }

      // pb36's ?? (#4208) where it is no suffix; after a bracket or a string it needs a blank, as pbc's lexer has it
      if (two == "??") {
        tokens.Add(Make(PbTokenKind.Symbol, "??", at) with { GluedCoalesce = at > 0 && line[at - 1] is ')' or ']' or '}' or '"' });
        at += 2;
        continue;
      }

      // pb36's nullable mark apart from its type, LONG ?, and x?.m of an element or parentheses
      if (c == '?' && line[..at].TrimEnd() is [.., var before] && (IsPart(before) || before == ')')) {
        tokens.Add(Make(PbTokenKind.Symbol, "?", at));
        ++at;
        continue;
      }

      if ("()=<>+-*/\\^&,.:;#[]@{}".Contains(c, StringComparison.Ordinal)) {
        tokens.Add(Make(PbTokenKind.Symbol, c.ToString(), at));
        statementStart = c == ':';
        ++at;
        continue;
      }

      throw new PbSyntaxException(file, number, $"unexpected character '{c}'");
    }

    return tokens;
  }

  /// <summary>pb36's operators of more than one character the lexer reads as one symbol, longest first, with the removed <c>&lt;&lt;&lt;</c> and <c>|</c> that the parser names the replacement of.</summary>
  private static readonly string[] _operators = ["<>>=", "<<>=", ">>>=", "<<<=", "<<=", ">>=", ">>>", "<<>", "<>>", "<<<", "<<", ">>", "+=", "-=", "*=", "/=", "\\=", "^=", "&=", "|=", "|"];

  /// <summary>Whether a value - a digit, a string, a <c>$</c> - follows a suffix after blanks, as PB-Compiler's lexer tests it.</summary>
  private static bool GluedValue(string line, int at) {
    while (at < line.Length && line[at] is ' ' or '\t')
      ++at;
    return at < line.Length && (char.IsAsciiDigit(line[at]) || line[at] is '"' or '$');
  }

  private static bool IsPart(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

  /// <summary>The text of a line before a comment that starts with <c>'</c> outside a string.</summary>
  private static string WithoutComment(string text) {
    var quoted = false;
    for (var at = 0; at < text.Length; ++at) {
      if (text[at] == '"')
        quoted = !quoted;
      else if (!quoted && text[at] == '\'')
        return text[..at];
    }

    return text;
  }

  /// <summary>The items of <c>DATA</c> as written: up to the end of the line; a <c>'</c> outside quotes is part of an item, as the compiler reads it.</summary>
  private static string DataText(string text) => text.Trim();

  /// <summary>The statements a file number with its '#' follows directly.</summary>
  private static readonly HashSet<string> _fileStatements = new(StringComparer.OrdinalIgnoreCase) {
    "PRINT", "WRITE", "INPUT", "GET", "PUT", "CLOSE", "SEEK", "FIELD", "LOCK", "UNLOCK"
  };

  /// <summary>The type suffix at a position, the longest one: <c>&amp;&amp;</c> before <c>&amp;</c>, <c>???</c> before <c>??</c>.</summary>
  private static string Suffix(string line, ref int at) {
    if (at >= line.Length)
      return "";

    var c = line[at];
    switch (c) {
      case '%' or '!' or '$':
        ++at;
        return c.ToString();
      case '&' when at + 1 < line.Length && line[at + 1] == '&':
        at += 2;
        return "&&";
      case '&' when !(at + 1 < line.Length && line[at + 1] is 'H' or 'h' or 'O' or 'o' or 'B' or 'b' or (>= '0' and <= '7')):
        ++at;
        return "&";
      case '#' or '@':
        var doubled = at + 1 < line.Length && line[at + 1] == c;
        at += doubled ? 2 : 1;
        return doubled ? new string(c, 2) : c.ToString();
      case '?':
        var run = 0;
        while (at + run < line.Length && line[at + run] == '?' && run < 3)
          ++run;
        at += run;
        return new string('?', run);
      default:
        return "";
    }
  }

  /// <summary>A radix literal at a position: <c>&amp;H</c> hexadecimal, <c>&amp;O</c> or <c>&amp;</c> octal, <c>&amp;B</c> binary; its length, value and the bits that pick its type.</summary>
  private static (int Length, long Value, int Bits)? Radix(string line, int at) {
    if (at + 1 >= line.Length)
      return null;

    var letter = char.ToUpperInvariant(line[at + 1]);
    var (radix, skip) = letter switch {
      'H' => (16, 2),
      'O' => (8, 2),
      'B' => (2, 2),
      >= '0' and <= '7' => (8, 1),
      _ => (0, 0)
    };
    if (radix == 0)
      return null;

    var start = at + skip;
    var end = start;
    while (end < line.Length && char.IsAsciiHexDigit(line[end]) && DigitValue(line[end]) < radix)
      ++end;
    if (end == start)
      return null;

    ulong value = 0;
    foreach (var digit in line[start..end])
      value = unchecked(value * (ulong)radix + (ulong)DigitValue(digit));
    // Without a leading zero the value's bit length picks the type and the value is read signed at it
    // (&HFFFF and &O177777 are the INTEGER -1); a leading zero reads it unsigned, widened to the
    // narrowest type it fits (&H0FFFF is the LONG 65535), as PB-Compiler's lexer reads it
    // (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Syntax/Lexer.cs; LGPL-3.0-or-later)
    var bits = line[start] == '0'
      ? value <= 0x7FFF ? 15 : value <= 0x7FFFFFFF ? 31 : 64
      : 64 - System.Numerics.BitOperations.LeadingZeroCount(value);
    return (end - at, (long)value, bits);
  }

  private static int DigitValue(char c) => char.IsAsciiDigit(c) ? c - '0' : char.ToUpperInvariant(c) - 'A' + 10;

  private static PbToken Number(string line, ref int at, Func<PbTokenKind, string, int, PbToken> make) {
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

    // An exponent has a digit, after its sign if it has one.
    if (at < line.Length && line[at] is 'E' or 'e' or 'D' or 'd' && at + 1 < line.Length
        && (char.IsAsciiDigit(line[at + 1]) || line[at + 1] is '+' or '-' && at + 2 < line.Length && char.IsAsciiDigit(line[at + 2]))) {
      isFloat = true;
      var exponentDouble = line[at] is 'D' or 'd';
      ++at;
      if (line[at] is '+' or '-')
        ++at;
      while (at < line.Length && char.IsAsciiDigit(line[at]))
        ++at;
      if (exponentDouble) {
        var text = line[start..at].Replace('D', 'E').Replace('d', 'E');
        return make(PbTokenKind.Float, text, start) with { Float = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), Suffix = "#" };
      }
    }

    var digits = line[start..at];
    var suffix = Suffix(line, ref at);
    // The significant digits start at the first one that is not zero, as PB-Compiler's parser counts them.
    var significant = digits.TakeWhile(c => c is not ('E' or 'e')).Where(char.IsAsciiDigit).SkipWhile(c => c == '0').Count();
    if (isFloat || suffix is "#" or "##" or "!" or "@" or "@@" || !long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var integer))
      return make(PbTokenKind.Float, digits, start) with { Float = double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture), Suffix = suffix, Digits = significant };

    return make(PbTokenKind.Integer, digits, start) with { Integer = integer, Suffix = suffix, Digits = significant };
  }

}

/// <summary>
/// The value of a constant expression of integers and equates, as <c>$IF</c> and an equate's
/// definition need it before the parser runs: <c>NOT</c>, <c>AND</c>, <c>OR</c>, <c>XOR</c>, the
/// comparisons (-1 for true), <c>+</c>, <c>-</c>, <c>*</c>, <c>\</c>, <c>MOD</c>, a sign and
/// parentheses.
/// </summary>
internal sealed class PbConstantReader(IReadOnlyList<PbToken> tokens, IReadOnlyDictionary<string, long> equates) {

  private int _at;

  /// <summary>Reads the whole token list as one expression.</summary>
  public bool TryRead(out long value) {
    value = 0;
    try {
      value = this.Logical();
      return this._at == tokens.Count;
    } catch (InvalidOperationException) {
      return false;
    } catch (DivideByZeroException) {
      return false;
    }
  }

  private PbToken? Peek => this._at < tokens.Count ? tokens[this._at] : null;

  private bool Take(string word) {
    if (this.Peek is { } token && token.Is(word)) {
      ++this._at;
      return true;
    }

    return false;
  }

  private long Logical() {
    var left = this.Not();
    while (true) {
      if (this.Take("AND"))
        left &= this.Not();
      else if (this.Take("OR"))
        left |= this.Not();
      else if (this.Take("XOR"))
        left ^= this.Not();
      else
        return left;
    }
  }

  private long Not() => this.Take("NOT") ? ~this.Not() : this.Comparison();

  private long Comparison() {
    var left = this.Additive();
    foreach (var op in (string[])["=", "<>", "<=", ">=", "<", ">"]) {
      if (!this.Take(op))
        continue;

      var right = this.Additive();
      var result = op switch {
        "=" => left == right,
        "<>" => left != right,
        "<=" => left <= right,
        ">=" => left >= right,
        "<" => left < right,
        _ => left > right
      };
      return result ? -1 : 0;
    }

    return left;
  }

  private long Additive() {
    var left = this.Multiplicative();
    while (true) {
      if (this.Take("+"))
        left += this.Multiplicative();
      else if (this.Take("-"))
        left -= this.Multiplicative();
      else
        return left;
    }
  }

  private long Multiplicative() {
    var left = this.Unary();
    while (true) {
      if (this.Take("*"))
        left *= this.Unary();
      else if (this.Take("\\"))
        left /= this.Unary();
      else if (this.Take("MOD"))
        left %= this.Unary();
      else
        return left;
    }
  }

  private long Unary() {
    if (this.Take("-"))
      return -this.Unary();
    if (this.Take("+"))
      return this.Unary();

    var token = this.Peek ?? throw new InvalidOperationException();
    ++this._at;
    switch (token.Kind) {
      case PbTokenKind.Integer:
        return token.Integer;
      case PbTokenKind.Equate when equates.TryGetValue(token.Text, out var value):
        return value;
      case PbTokenKind.Symbol when token.Text == "(":
        var inner = this.Logical();
        return this.Take(")") ? inner : throw new InvalidOperationException();
      default:
        throw new InvalidOperationException();
    }
  }

}

/// <summary>The tokens of a source, read by the lexer beforehand, as the generated parser asks for them; the last one, <see cref="PbTokenKind.Eof"/>, again and again.</summary>
internal sealed class PbTokenSource(List<PbToken> tokens) : ITokenSource<PbToken> {

  private int _next;

  /// <inheritdoc />
  public PbToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

}
