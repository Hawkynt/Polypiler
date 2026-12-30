using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>A node of a constant perl pattern (perlre), the subset <see cref="PerlRegex.Parse"/> reads.</summary>
internal abstract record PerlRegexNode;

/// <summary>One code unit of a set of ranges, or of their complement.</summary>
internal sealed record PerlRegexClass(IReadOnlyList<(int Low, int High)> Ranges, bool Negated) : PerlRegexNode;

/// <summary>Nodes one after the other.</summary>
internal sealed record PerlRegexSequence(IReadOnlyList<PerlRegexNode> Items) : PerlRegexNode;

/// <summary>Alternatives, tried left to right.</summary>
internal sealed record PerlRegexAlternation(IReadOnlyList<PerlRegexNode> Alternatives) : PerlRegexNode;

/// <summary>A group: capturing with its number (from 1), or <c>(?: )</c> with 0.</summary>
internal sealed record PerlRegexGroup(PerlRegexNode Body, int Number) : PerlRegexNode;

/// <summary>A quantifier: at least <see cref="Min"/>, at most <see cref="Max"/> (<see langword="null"/> for no bound) times.</summary>
internal sealed record PerlRegexRepeat(PerlRegexNode Body, int Min, int? Max, bool Greedy) : PerlRegexNode;

/// <summary>A zero-width assertion: <c>^ $ \A \z \Z \b \B</c>.</summary>
internal sealed record PerlRegexAssertion(string Kind) : PerlRegexNode;

/// <summary><c>(?= )</c> or <c>(?! )</c>.</summary>
internal sealed record PerlRegexLookahead(PerlRegexNode Body, bool Negated) : PerlRegexNode;

/// <summary><c>\K</c>: what matched before it is kept out of the match.</summary>
internal sealed record PerlRegexKeep : PerlRegexNode;

/// <summary>
/// The reader of a constant pattern (perlre, rung 3): literals and escapes, <c>.</c>, <c>\d \D \w \W
/// \s \S</c>, bracketed classes and ranges, <c>^ $ \A \z \Z \b \B</c>, groups <c>( )</c> and <c>(?: )</c>,
/// alternation, the quantifiers <c>* + ? {n} {n,} {n,m}</c> greedy and lazy, <c>(?= )</c>, <c>(?! )</c> and
/// <c>\K</c>. Anything else is refused with the construct it names, never read some other way.
/// </summary>
internal sealed class PerlRegex {

  private readonly string _text;
  private int _at;

  /// <summary>The number of capturing groups.</summary>
  public int Groups { get; private set; }

  private PerlRegex(string text) => this._text = text;

  /// <summary>The tree of a pattern and the number of its groups.</summary>
  /// <exception cref="FormatException">The pattern holds a construct outside the subset; the message names it.</exception>
  public static (PerlRegexNode Root, int Groups) Parse(string text) {
    var reader = new PerlRegex(text);
    var root = reader.Alternation();
    if (reader._at < text.Length)
      throw new FormatException($"unmatched ')' in the pattern");
    return (root, reader.Groups);
  }

  internal static readonly (int, int)[] Digits = [('0', '9')];
  internal static readonly (int, int)[] Word = [('0', '9'), ('A', 'Z'), ('_', '_'), ('a', 'z')];
  internal static readonly (int, int)[] Space = [('\t', '\r'), (' ', ' ')];

  private bool More => this._at < this._text.Length;

  private char Peek => this._text[this._at];

  private PerlRegexNode Alternation() {
    var alternatives = new List<PerlRegexNode> { this.Sequence() };
    while (this.More && this.Peek == '|') {
      ++this._at;
      alternatives.Add(this.Sequence());
    }
    return alternatives.Count == 1 ? alternatives[0] : new PerlRegexAlternation(alternatives);
  }

  private PerlRegexNode Sequence() {
    var items = new List<PerlRegexNode>();
    while (this.More && this.Peek is not ('|' or ')')) {
      var atom = this.Atom();
      items.Add(this.Quantified(atom));
    }
    return items.Count == 1 ? items[0] : new PerlRegexSequence(items);
  }

  private PerlRegexNode Quantified(PerlRegexNode atom) {
    if (!this.More)
      return atom;
    int min;
    int? max;
    switch (this.Peek) {
      case '*': (min, max) = (0, null); ++this._at; break;
      case '+': (min, max) = (1, null); ++this._at; break;
      case '?': (min, max) = (0, 1); ++this._at; break;
      case '{' when this.Braces() is { } braces: (min, max) = braces; break;
      default: return atom;
    }
    if (atom is PerlRegexAssertion or PerlRegexKeep or PerlRegexLookahead)
      throw new FormatException("a quantifier of an assertion");
    var greedy = true;
    if (this.More && this.Peek == '?') {
      greedy = false;
      ++this._at;
    } else if (this.More && this.Peek == '+') {
      throw new FormatException("a possessive quantifier");
    }
    if (this.More && this.Peek is '*' or '+' or '?')
      throw new FormatException("a nested quantifier");
    return new PerlRegexRepeat(atom, min, max, greedy);
  }

  /// <summary><c>{n}</c>, <c>{n,}</c> or <c>{n,m}</c>; <see langword="null"/>, consuming nothing, where the brace is a literal.</summary>
  private (int, int?)? Braces() {
    var close = this._text.IndexOf('}', this._at);
    if (close < 0)
      return null;
    var inside = this._text[(this._at + 1)..close];
    var comma = inside.IndexOf(',');
    var low = comma < 0 ? inside : inside[..comma];
    if (!IsNumber(low))
      return null;
    int? high;
    if (comma < 0) {
      high = int.Parse(low, CultureInfo.InvariantCulture);
    } else if (comma == inside.Length - 1) {
      high = null;
    } else if (IsNumber(inside[(comma + 1)..])) {
      high = int.Parse(inside[(comma + 1)..], CultureInfo.InvariantCulture);
    } else {
      return null;
    }
    var min = int.Parse(low, CultureInfo.InvariantCulture);
    if (high < min)
      throw new FormatException("a quantifier {n,m} with m below n");
    this._at = close + 1;
    return (min, high);
  }

  private static bool IsNumber(string text) => text.Length is > 0 and <= 5 && text.All(char.IsAsciiDigit);

  private PerlRegexNode Atom() {
    var c = this.Peek;
    ++this._at;
    switch (c) {
      case '.':
        return new PerlRegexClass([('\n', '\n')], true);
      case '^':
        return new PerlRegexAssertion("^");
      case '$':
        return new PerlRegexAssertion("$");
      case '[':
        return this.Bracketed();
      case '(':
        return this.Group();
      case '*' or '+' or '?':
        throw new FormatException("a quantifier that follows nothing");
      case '\\':
        return this.Escape();
      default:
        return Literal(c);
    }
  }

  private static PerlRegexClass Literal(int c) => new([(c, c)], false);

  private PerlRegexNode Group() {
    if (this.More && this.Peek == '?') {
      if (this._at + 1 >= this._text.Length)
        throw new FormatException("an unterminated group");
      var kind = this._text[this._at + 1];
      this._at += 2;
      PerlRegexNode node = kind switch {
        ':' => new PerlRegexGroup(this.Alternation(), 0),
        '=' => new PerlRegexLookahead(this.Alternation(), false),
        '!' => new PerlRegexLookahead(this.Alternation(), true),
        '<' when this.More && this.Peek is '=' or '!' => throw new FormatException("a lookbehind (?<= or (?<!"),
        '<' or '\'' or 'P' => throw new FormatException("a named capture"),
        _ => throw new FormatException($"the group (?{kind}")
      };
      this.Close();
      return node;
    }
    var number = ++this.Groups;
    var body = this.Alternation();
    this.Close();
    return new PerlRegexGroup(body, number);
  }

  private void Close() {
    if (!this.More || this.Peek != ')')
      throw new FormatException("an unterminated group");
    ++this._at;
  }

  private PerlRegexNode Escape() {
    if (!this.More)
      throw new FormatException("a trailing backslash");
    var e = this.Peek;
    ++this._at;
    switch (e) {
      case 'd': return new PerlRegexClass(Digits, false);
      case 'D': return new PerlRegexClass(Digits, true);
      case 'w': return new PerlRegexClass(Word, false);
      case 'W': return new PerlRegexClass(Word, true);
      case 's': return new PerlRegexClass(Space, false);
      case 'S': return new PerlRegexClass(Space, true);
      case 'A': return new PerlRegexAssertion("A");
      case 'z': return new PerlRegexAssertion("z");
      case 'Z': return new PerlRegexAssertion("Z");
      case 'b': return new PerlRegexAssertion("b");
      case 'B': return new PerlRegexAssertion("B");
      case 'K': return new PerlRegexKeep();
      default: return Literal(this.EscapedCharacter(e));
    }
  }

  /// <summary>The code unit an escape other than a class or an assertion stands for.</summary>
  private int EscapedCharacter(char e) {
    switch (e) {
      case 'n': return '\n';
      case 't': return '\t';
      case 'r': return '\r';
      case 'f': return '\f';
      case 'e': return 0x1B;
      case 'a': return 0x07;
      case 'x': return this.Hex();
      case '0': return 0;
    }
    if (char.IsAsciiDigit(e))
      throw new FormatException($"the backreference \\{e}");
    if (char.IsAsciiLetter(e))
      throw new FormatException($"the escape \\{e}");
    return e;
  }

  private int Hex() {
    if (this.More && this.Peek == '{') {
      var close = this._text.IndexOf('}', this._at);
      if (close < 0)
        throw new FormatException("an unterminated \\x{");
      var digits = this._text[(this._at + 1)..close];
      this._at = close + 1;
      return int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) && value <= 0xFFFF
        ? value : throw new FormatException($"the escape \\x{{{digits}}}");
    }
    var end = this._at;
    while (end < this._text.Length && end - this._at < 2 && char.IsAsciiHexDigit(this._text[end]))
      ++end;
    var hex = this._text[this._at..end];
    this._at = end;
    return hex.Length == 0 ? 0 : int.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
  }

  private PerlRegexClass Bracketed() {
    var negated = false;
    if (this.More && this.Peek == '^') {
      negated = true;
      ++this._at;
    }
    var ranges = new List<(int, int)>();
    var first = true;
    while (true) {
      if (!this.More)
        throw new FormatException("an unterminated [");
      var c = this.Peek;
      if (c == ']' && !first) {
        ++this._at;
        break;
      }
      first = false;
      if (c == '[' && this._at + 1 < this._text.Length && this._text[this._at + 1] is ':' or '=' or '.')
        throw new FormatException("a POSIX class [: :]");
      var low = this.ClassMember(ranges);
      if (low is null)
        continue;
      if (this._at + 1 < this._text.Length && this.Peek == '-' && this._text[this._at + 1] != ']') {
        ++this._at;
        var high = this.ClassMember(ranges) ?? throw new FormatException("a range that ends in a class");
        if (high < low)
          throw new FormatException("a range out of order");
        ranges.Add((low.Value, high));
      } else {
        ranges.Add((low.Value, low.Value));
      }
    }
    return new PerlRegexClass(ranges, negated);
  }

  /// <summary>One member of a bracketed class: a code unit, or <see langword="null"/> where it was a class escape added to <paramref name="ranges"/>.</summary>
  private int? ClassMember(List<(int, int)> ranges) {
    var c = this.Peek;
    ++this._at;
    if (c != '\\')
      return c;
    if (!this.More)
      throw new FormatException("a trailing backslash");
    var e = this.Peek;
    ++this._at;
    switch (e) {
      case 'd': ranges.AddRange(Digits); return null;
      case 'w': ranges.AddRange(Word); return null;
      case 's': ranges.AddRange(Space); return null;
      case 'D' or 'W' or 'S': throw new FormatException($"the negated class \\{e} inside [ ]");
      case 'b': return '\b';
    }
    return this.EscapedCharacter(e);
  }

}
