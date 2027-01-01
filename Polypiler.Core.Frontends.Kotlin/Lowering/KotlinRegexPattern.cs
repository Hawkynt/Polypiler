using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// A pattern of <c>java.util.regex</c>, as Kotlin's <c>Regex</c> on the JVM reads it, translated into
/// the canonical form of <see cref="Polypiler.Core.IR.RegexRuntime"/> with the same meaning (#2698):
/// every character a <c>\uHHHH</c> escape, every set of characters an explicit class. Java's <c>$</c>
/// matches at the end and before a final line terminator but not between <c>\r</c> and <c>\n</c>;
/// <c>.</c> takes no line terminator; <c>\d</c>, <c>\w</c>, <c>\s</c> and <c>\b</c> are ASCII;
/// <c>(?i)</c> folds ASCII letters and holds to the end of its group. <c>RegexOption.IGNORE_CASE</c>,
/// to which Kotlin adds <c>UNICODE_CASE</c>, folds every character by the simple mappings of
/// <c>Character.toUpperCase</c> and <c>toLowerCase</c>, as Java's predicates do. Java matches code points: where
/// <c>.</c>, a negated class or a negated shorthand meets a surrogate pair it takes both units, which
/// the translation writes out as an alternative before the class. What the subset leaves out throws an
/// <see cref="ArgumentException"/> whose message names it.
/// </summary>
internal sealed class KotlinRegexPattern {

  /// <summary>The line terminators of Java's <c>.</c> and <c>$</c> without <c>UNIX_LINES</c>.</summary>
  private static readonly (int Low, int High)[] _terminators = [(0x0A, 0x0A), (0x0D, 0x0D), (0x85, 0x85), (0x2028, 0x2029)];

  /// <summary>Java's <c>\d</c>.</summary>
  private static readonly (int Low, int High)[] _digits = [(0x30, 0x39)];

  /// <summary>Java's <c>\w</c>, which <c>\b</c> also goes by.</summary>
  private static readonly (int Low, int High)[] _word = [(0x30, 0x39), (0x41, 0x5A), (0x5F, 0x5F), (0x61, 0x7A)];

  /// <summary>Java's <c>\s</c>: <c>[ \t\n\x0B\f\r]</c>.</summary>
  private static readonly (int Low, int High)[] _space = [(0x09, 0x0D), (0x20, 0x20)];

  /// <summary>A surrogate pair, which Java takes as one character.</summary>
  private const string Pair = @"[\uD800-\uDBFF][\uDC00-\uDFFF]";

  /// <summary>The end of the subject.</summary>
  private const string End = @"(?![\u0000-\uFFFF])";

  /// <summary>The simple upper and lower mappings of the code units, as <c>Character.toUpperCase</c> and <c>toLowerCase</c> give them: where the full mapping is one code unit, and U+0130's lower <c>i</c>.</summary>
  private static readonly Lazy<(char[] Upper, char[] Lower)> _simple = new(() => {
    var upper = new char[0x10000];
    var lower = new char[0x10000];
    for (var unit = 0; unit < 0x10000; ++unit)
      upper[unit] = lower[unit] = (char)unit;

    foreach (var (point, mapping) in IrCaseMapping.UpperMappings)
      if (point < 0x10000 && mapping.Length == 1)
        upper[point] = mapping[0];

    foreach (var (point, mapping) in IrCaseMapping.LowerMappings)
      if (point < 0x10000 && mapping.Length == 1)
        lower[point] = mapping[0];

    lower[0x130] = 'i';
    return (upper, lower);
  });

  /// <summary>
  /// Where a value of <c>Regex.escape</c> stands in the canonical pattern (#3761): a character the canonical form,
  /// which escapes every character it matches, never writes itself.
  /// </summary>
  public const char Hole = '\uE000';

  private readonly string _pattern;
  private readonly IReadOnlySet<int> _holes;
  private readonly bool _unicodeCase;
  private int _at;
  private bool _ignoreCase;

  private KotlinRegexPattern(string pattern, bool ignoreCase, IReadOnlySet<int> holes) {
    this._pattern = pattern;
    this._holes = holes;
    this._ignoreCase = ignoreCase;
    this._unicodeCase = ignoreCase;
  }

  /// <summary>The number of holes the translation took as literal text, each a <see cref="Hole"/> in the canonical pattern.</summary>
  public int Holes { get; private set; }

  /// <summary>The number of capturing groups of the pattern.</summary>
  public int Groups { get; private set; }

  /// <summary>The pattern in the canonical form, to search with.</summary>
  public string Canonical { get; private set; } = "";

  /// <summary>The pattern in the canonical form that matches only the whole subject, as <c>Matcher.matches</c> does.</summary>
  public string Whole => "^(?:" + this.Canonical + ")" + End;

  /// <summary>Translates a pattern.</summary>
  /// <param name="pattern">The pattern as <c>java.util.regex.Pattern</c> reads it.</param>
  /// <param name="ignoreCase">Whether <c>RegexOption.IGNORE_CASE</c> is given.</param>
  /// <param name="holes">
  /// The positions in <paramref name="pattern"/> of the values of <c>Regex.escape</c>, one character each, which
  /// the program supplies when it runs; where one stands as an atom it becomes a <see cref="Hole"/> and counts in
  /// <see cref="Holes"/>; one read as anything else does not count.
  /// </param>
  /// <returns>The translation.</returns>
  /// <exception cref="ArgumentException">The pattern is outside the subset or no pattern of Java's; the message names what.</exception>
  public static KotlinRegexPattern Translate(string pattern, bool ignoreCase, IReadOnlySet<int>? holes = null) {
    var translation = new KotlinRegexPattern(pattern, ignoreCase, holes ?? new HashSet<int>());
    translation.Canonical = translation.Alternatives();
    if (translation._at < pattern.Length)
      throw new ArgumentException("a ')' without its '('");

    return translation;
  }

  private bool AtEnd => this._at >= this._pattern.Length;

  private char Peek(int ahead = 0) => this._at + ahead < this._pattern.Length ? this._pattern[this._at + ahead] : '\0';

  private string Alternatives() {
    var written = new StringBuilder(this.Sequence());
    while (!this.AtEnd && this.Peek() == '|') {
      ++this._at;
      written.Append('|').Append(this.Sequence());
    }

    return written.ToString();
  }

  private string Sequence() {
    var written = new StringBuilder();
    while (!this.AtEnd && this.Peek() is not ('|' or ')')) {
      var hole = this._holes.Contains(this._at);
      var (atom, repeatable) = hole ? this.Escaped() : this.Atom();
      written.Append(atom);
      var quantifier = this.Quantifier();
      if (quantifier.Length > 0 && hole)
        throw new ArgumentException("a quantifier after Regex.escape");

      if (quantifier.Length > 0 && !repeatable)
        throw new ArgumentException("a quantifier with nothing to repeat");

      written.Append(quantifier);
    }

    return written.ToString();
  }

  private string Quantifier() {
    var start = this._at;
    switch (this.Peek()) {
      case '*' or '+' or '?':
        ++this._at;
        break;
      case '{': {
        ++this._at;
        var low = this.Number();
        if (low is null)
          throw new ArgumentException("a '{' that starts no repetition");

        if (this.Peek() == ',') {
          ++this._at;
          var high = this.Number();
          if (high is { } top && top < low)
            throw new ArgumentException("a repetition whose bounds are out of order");
        }

        if (this.Peek() != '}')
          throw new ArgumentException("a repetition without its '}'");

        ++this._at;
        break;
      }
      default:
        return "";
    }

    if (this.Peek() == '+')
      throw new ArgumentException("a possessive quantifier");

    if (this.Peek() == '?')
      ++this._at;

    return this._pattern[start..this._at];
  }

  private int? Number() {
    var start = this._at;
    while (char.IsAsciiDigit(this.Peek()))
      ++this._at;

    return this._at == start ? null : int.Parse(this._pattern[start..this._at], CultureInfo.InvariantCulture);
  }

  private (string Atom, bool Repeatable) Atom() {
    var unit = this._pattern[this._at++];
    switch (unit) {
      case '(':
        return this.Group();
      case '[':
        return (this.Class(), true);
      case '.':
        return (Negated(_terminators), true);
      case '^':
        return ("^", false);
      case '$':
        return (EndOfLine(), false);
      case '\\':
        return this.Escape();
      case '*' or '+' or '?' or '{':
        throw new ArgumentException("a quantifier with nothing to repeat");
      default:
        if (char.IsSurrogate(unit))
          throw new ArgumentException("a character outside the Basic Multilingual Plane");

        return (this.Literal(unit), true);
    }
  }

  /// <summary>
  /// A value of <c>Regex.escape</c>: <c>\Q…\E</c>, which matches its text and nothing else, as one sequence; under
  /// a folded case its letters would fold too, which the program's text, unknown here, cannot be translated for.
  /// </summary>
  private (string Atom, bool Repeatable) Escaped() {
    if (this._ignoreCase)
      throw new ArgumentException("Regex.escape where case is ignored");

    ++this._at;
    ++this.Holes;
    return (Hole.ToString(), true);
  }

  /// <summary>Java's <c>$</c>: the end, or before a final line terminator, not between <c>\r</c> and <c>\n</c>.</summary>
  private static string EndOfLine() => @"(?=(?:\u000D\u000A|(?<!\u000D)\u000A|[\u000D\u0085\u2028\u2029])?" + End + ")";

  private (string Atom, bool Repeatable) Group() {
    var saved = this._ignoreCase;
    string opening;
    var repeatable = true;
    if (this.Peek() != '?') {
      ++this.Groups;
      opening = "(";
    } else {
      ++this._at;
      var kind = this.Peek();
      switch (kind) {
        case ':':
          ++this._at;
          opening = "(?:";
          break;
        case '=' or '!':
          ++this._at;
          opening = "(?" + kind;
          repeatable = false;
          break;
        case '<' when this.Peek(1) is '=' or '!':
          opening = "(?<" + this.Peek(1);
          this._at += 2;
          repeatable = false;
          break;
        case '<':
          throw new ArgumentException("a named group");
        case '>':
          throw new ArgumentException("an atomic group");
        default: {
          var on = true;
          var flags = new StringBuilder();
          while (this.Peek() is 'i' or '-') {
            if (this.Peek() == '-')
              on = false;
            else
              this._ignoreCase = on;

            flags.Append(this._pattern[this._at++]);
          }

          if (this.Peek() == ')' && flags.Length > 0) {
            // (?i): the flag holds to the end of the group around it, which keeps it.
            ++this._at;
            return ("", false);
          }

          if (this.Peek() != ':' || flags.Length == 0) {
            this._ignoreCase = saved;
            throw new ArgumentException(this.AtEnd ? "a group not closed" : $"the flag or group '(?{this.Peek()}'");
          }

          ++this._at;
          opening = "(?:";
          break;
        }
      }
    }

    var inside = this.Alternatives();
    this._ignoreCase = saved;
    if (this.Peek() != ')')
      throw new ArgumentException("a group not closed");

    ++this._at;
    return (opening + inside + ")", repeatable);
  }

  private (string Atom, bool Repeatable) Escape() {
    if (this.AtEnd)
      throw new ArgumentException("a '\\' at the end");

    var unit = this._pattern[this._at++];
    switch (unit) {
      case 'd':
        return (Set(_digits), true);
      case 'D':
        return (Negated(_digits), true);
      case 'w':
        return (Set(_word), true);
      case 'W':
        return (Negated(_word), true);
      case 's':
        return (Set(_space), true);
      case 'S':
        return (Negated(_space), true);
      case 'b':
        return ($"(?:(?<={Set(_word)})(?!{Set(_word)})|(?<!{Set(_word)})(?={Set(_word)}))", false);
      case 'B':
        return ($"(?:(?<={Set(_word)})(?={Set(_word)})|(?<!{Set(_word)})(?!{Set(_word)}))", false);
      case 'A':
        return ("^", false);
      case 'z':
        return (End, false);
      case 'Z':
        return (EndOfLine(), false);
      default:
        return (this.Literal(this.EscapedUnit(unit)), true);
    }
  }

  /// <summary>The character of an escape that stands for one: <c>\t</c>, <c>\x41</c>, <c>\.</c>.</summary>
  private char EscapedUnit(char unit) {
    switch (unit) {
      case 't':
        return '\t';
      case 'n':
        return '\n';
      case 'r':
        return '\r';
      case 'f':
        return '\f';
      case 'a':
        return '\a';
      case 'e':
        return '\u001B';
      case '0': {
        var value = 0;
        var digits = 0;
        while (digits < 3 && this.Peek() is >= '0' and <= '7' && value * 8 + (this.Peek() - '0') <= 0xFF) {
          value = value * 8 + (this._pattern[this._at++] - '0');
          ++digits;
        }

        return digits == 0 ? throw new ArgumentException("an octal escape without digits") : (char)value;
      }
      case 'x' when this.Peek() != '{':
        return (char)this.Hex(2);
      case 'u':
        return this.Hex(4) is var code && char.IsSurrogate((char)code) ? throw new ArgumentException("a character outside the Basic Multilingual Plane") : (char)code;
      case 'c' when !this.AtEnd:
        return (char)(this._pattern[this._at++] ^ 64);
      case >= '1' and <= '9':
        throw new ArgumentException("a backreference");
      case 'k':
        throw new ArgumentException("a backreference");
      case 'p' or 'P':
        throw new ArgumentException("a property escape");
      case 'Q':
        throw new ArgumentException("a quotation \\Q…\\E");
      default:
        if (char.IsAsciiLetterOrDigit(unit))
          throw new ArgumentException($"the escape '\\{unit}'");

        if (char.IsSurrogate(unit))
          throw new ArgumentException("a character outside the Basic Multilingual Plane");

        return unit;
    }
  }

  private int Hex(int count) {
    if (this._at + count > this._pattern.Length || !int.TryParse(this._pattern.AsSpan(this._at, count), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
      throw new ArgumentException("a hexadecimal escape without its digits");

    this._at += count;
    return value;
  }

  private string Literal(char unit) {
    if (!this._ignoreCase)
      return Unit(unit);

    if (!this._unicodeCase)
      return char.IsAsciiLetter(unit) ? Set([(char.ToUpperInvariant(unit), char.ToUpperInvariant(unit)), (char.ToLowerInvariant(unit), char.ToLowerInvariant(unit))]) : Unit(unit);

    // Java's SingleU: the code units whose lower mapping of the upper mapping is the character's.
    var (upper, lower) = _simple.Value;
    var key = lower[upper[unit]];
    var units = Units().Where(candidate => candidate == key || lower[upper[candidate]] == key).Select(candidate => ((int)candidate, (int)candidate)).ToList();
    return units.Count == 1 && units[0].Item1 == unit ? Unit(unit) : Set(units);
  }

  /// <summary>The code units of the Basic Multilingual Plane but the surrogates.</summary>
  private static IEnumerable<char> Units() => Enumerable.Range(0, 0x10000).Where(unit => unit is < 0xD800 or > 0xDFFF).Select(unit => (char)unit);

  /// <summary>Java's class under <c>UNICODE_CASE</c>: a code unit, its upper mapping or the lower mapping of that in the set.</summary>
  private static List<(int Low, int High)> UnicodeFolded(List<(int Low, int High)> ranges) {
    var (upper, lower) = _simple.Value;
    bool In(int unit) => ranges.Any(range => range.Low <= unit && unit <= range.High);
    return [.. Units().Where(unit => In(unit) || In(upper[unit]) || In(lower[upper[unit]])).Select(unit => ((int)unit, (int)unit))];
  }

  private string Class() {
    var negated = this.Peek() == '^';
    if (negated)
      ++this._at;

    if (this.Peek() == ']')
      throw new ArgumentException("an empty class");

    var ranges = new List<(int Low, int High)>();
    while (true) {
      if (this.AtEnd)
        throw new ArgumentException("a class not closed");

      var unit = this._pattern[this._at];
      if (unit == ']') {
        ++this._at;
        break;
      }

      if (unit == '[')
        throw new ArgumentException("a class in a class");

      if (unit == '&' && this.Peek(1) == '&')
        throw new ArgumentException("an intersection of classes");

      if (this.ClassShorthand() is { } shorthand) {
        ranges.AddRange(shorthand);
        continue;
      }

      var low = this.ClassUnit();
      if (this.Peek() == '-' && this.Peek(1) is not (']' or '\0')) {
        ++this._at;
        if (this.Peek() == '[' || this.Peek() == '\\' && this.Peek(1) is 'd' or 'D' or 'w' or 'W' or 's' or 'S')
          throw new ArgumentException("a range to a class");

        var high = this.ClassUnit();
        if (high < low)
          throw new ArgumentException("a range out of order");

        ranges.Add((low, high));
      } else {
        ranges.Add((low, low));
      }
    }

    if (ranges.Any(range => range.Low <= 0xDFFF && range.High >= 0xD800))
      throw new ArgumentException("a class of surrogates");

    if (this._ignoreCase)
      ranges = this._unicodeCase ? UnicodeFolded(ranges) : [.. ranges, .. Folded(ranges)];

    return negated ? Negated(ranges) : Set(ranges);
  }

  /// <summary><c>\d</c>, <c>\w</c>, <c>\s</c> in a class: their sets; the negated ones are refused there.</summary>
  private (int Low, int High)[]? ClassShorthand() {
    if (this.Peek() != '\\')
      return null;

    switch (this.Peek(1)) {
      case 'd' or 'w' or 's':
        var set = this.Peek(1) switch { 'd' => _digits, 'w' => _word, _ => _space };
        this._at += 2;
        return set;
      case 'D' or 'W' or 'S':
        throw new ArgumentException("a negated class in a class");
      default:
        return null;
    }
  }

  private char ClassUnit() {
    var unit = this._pattern[this._at++];
    if (unit != '\\')
      return char.IsSurrogate(unit) ? throw new ArgumentException("a character outside the Basic Multilingual Plane") : unit;

    if (this.AtEnd)
      throw new ArgumentException("a '\\' at the end");

    var escaped = this._pattern[this._at++];
    return escaped is 'b' or 'B' or 'A' or 'z' or 'Z' ? throw new ArgumentException($"the escape '\\{escaped}' in a class") : this.EscapedUnit(escaped);
  }

  /// <summary>The ASCII letters of the ranges in their other case, as Java's <c>CASE_INSENSITIVE</c> without <c>UNICODE_CASE</c> folds them.</summary>
  private static IEnumerable<(int Low, int High)> Folded(IEnumerable<(int Low, int High)> ranges) {
    foreach (var (low, high) in ranges) {
      var upper = (Math.Max(low, 'A'), Math.Min(high, 'Z'));
      if (upper.Item1 <= upper.Item2)
        yield return (upper.Item1 + 32, upper.Item2 + 32);

      var lower = (Math.Max(low, 'a'), Math.Min(high, 'z'));
      if (lower.Item1 <= lower.Item2)
        yield return (lower.Item1 - 32, lower.Item2 - 32);
    }
  }

  private static string Unit(int unit) => "\\u" + unit.ToString("X4", CultureInfo.InvariantCulture);

  private static string Ranges(IEnumerable<(int Low, int High)> ranges) {
    var written = new StringBuilder();
    var merged = new List<(int Low, int High)>();
    foreach (var range in ranges.OrderBy(range => range.Low)) {
      if (merged.Count > 0 && range.Low <= merged[^1].High + 1)
        merged[^1] = (merged[^1].Low, Math.Max(merged[^1].High, range.High));
      else
        merged.Add(range);
    }

    foreach (var (low, high) in merged) {
      written.Append(Unit(low));
      if (high > low)
        written.Append('-').Append(Unit(high));
    }

    return written.ToString();
  }

  private static string Set(IEnumerable<(int Low, int High)> ranges) => "[" + Ranges(ranges) + "]";

  /// <summary>A negated set, which takes a surrogate pair whole as Java's code points do.</summary>
  private static string Negated(IEnumerable<(int Low, int High)> ranges) => "(?:" + Pair + "|[^" + Ranges(ranges) + "])";

}
