using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Polypiler.Core.IR;

/// <summary>
/// The regular expressions of the IR (#1399): ECMA-262's <c>RegExp.prototype.test</c> of a pattern
/// and flags as ECMAScript writes them, and the one conversion of such a pattern to the syntax of .NET
/// that matches exactly what ECMAScript matches, which the interpreter and the C# backend share.
/// </summary>
/// <remarks>
/// The subset: literal characters, the escapes <c>\d \w \s \D \W \S \t \n \v \f \r \0 \xHH \uHHHH \cX</c>
/// and those of a character that is no letter or digit, classes with ranges and negation, <c>.</c>,
/// <c>^</c>, <c>$</c>, the quantifiers <c>* + ? {n} {n,} {n,m}</c> greedy and lazy, groups <c>( )</c> and
/// <c>(?: )</c>, alternation, the flag <c>i</c> for patterns whose own characters are ASCII, and the
/// flag <c>u</c> without <c>i</c> (#3768) for patterns whose sets take no lone surrogate, with
/// <c>\u{H...}</c> and the property escape <c>\p{L}</c> of General_Category Letter. The
/// conversion writes every set of characters out, so that nothing depends on what .NET's classes,
/// anchors or case folding mean: <c>$</c> is <c>\z</c>, which does not match before a final line feed
/// as .NET's <c>$</c> does; <c>.</c> leaves out the four line terminators of ECMAScript, not only the
/// line feed; <c>\s</c> is ECMAScript's white space and line terminators, U+FEFF among them;
/// <c>\d</c> and <c>\w</c> are ASCII; and the flag <c>i</c> adds the other case of each ASCII letter,
/// which is what ECMAScript's <c>Canonicalize</c> without <c>u</c> does to a pattern of ASCII characters
/// (§22.2.2.7.3) - no <c>RegexOptions.IgnoreCase</c>, which would also match the Kelvin sign for a
/// <c>k</c>. The flags <c>g</c> and <c>y</c> carry state between calls, <c>m s v d</c> change the
/// meaning, and backreferences, lookaround, named groups, <c>\b</c> and every other property escape are
/// outside the subset: each is refused by name.
/// </remarks>
public static class RegexOperations {

  /// <summary>The options every converted pattern is compiled with.</summary>
  public const RegexOptions Options = RegexOptions.CultureInvariant;

  /// <summary>The regular-expression operations of the IR.</summary>
  public static IReadOnlyCollection<IrIntrinsicOp> Operations { get; } = [IrIntrinsicOp.RegexTest];

  private static readonly ConcurrentDictionary<(string Pattern, string Flags), Regex> _compiled = new();

  /// <summary>Whether an operation is one of the regular-expression operations.</summary>
  /// <param name="op">The operation.</param>
  /// <returns><see langword="true"/> for <see cref="IrIntrinsicOp.RegexTest"/>.</returns>
  public static bool IsRegex(IrIntrinsicOp op) => op == IrIntrinsicOp.RegexTest;

  /// <summary>The node that tests a subject against a regular expression.</summary>
  /// <param name="subject">The string tested.</param>
  /// <param name="pattern">The pattern, as ECMAScript writes it between the slashes.</param>
  /// <param name="flags">The flags, as ECMAScript writes them behind the pattern.</param>
  /// <returns>The <c>bool</c> node.</returns>
  public static IrIntrinsic Test(IrExpr subject, string pattern, string flags)
    => new(IrIntrinsicOp.RegexTest, IrType.Bool, [subject, new IrStrConst(pattern), new IrStrConst(flags)]);

  /// <summary>The pattern and the flags of a node of <see cref="IrIntrinsicOp.RegexTest"/> that <see cref="Problem"/> accepts.</summary>
  /// <param name="intrinsic">The node.</param>
  /// <returns>Pattern and flags.</returns>
  public static (string Pattern, string Flags) Of(IrIntrinsic intrinsic)
    => (((IrStrConst)intrinsic.Arguments[1]).Value, ((IrStrConst)intrinsic.Arguments[2]).Value);

  /// <summary>Whether a regular-expression operation takes the types, or <see langword="null"/> for an operation that is none.</summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments)
    => IsRegex(op) ? result.Representation == IrType.Bool && arguments.Count == 3 && arguments.All(argument => argument.IsString) : null;

  /// <summary>
  /// What is wrong with a well-typed node of a regular-expression operation beyond its types, or
  /// <see langword="null"/>: pattern and flags are string constants, and within the subset.
  /// </summary>
  /// <param name="intrinsic">The node.</param>
  /// <returns>The problem, or <see langword="null"/>.</returns>
  public static string? Problem(IrIntrinsic intrinsic) {
    if (!IsRegex(intrinsic.Op) || intrinsic.Arguments.Count != 3)
      return null;

    if (intrinsic.Arguments[1] is not IrStrConst || intrinsic.Arguments[2] is not IrStrConst)
      return $"the pattern and the flags of {intrinsic.Op} are not string constants";

    var (pattern, flags) = Of(intrinsic);
    return Refusal(pattern, flags) is { } refused ? $"{intrinsic.Op} of a regular expression with {refused}" : null;
  }

  /// <summary>What of a regular expression is outside the subset, or <see langword="null"/> when nothing is.</summary>
  /// <param name="pattern">The pattern, as ECMAScript writes it between the slashes.</param>
  /// <param name="flags">The flags.</param>
  /// <returns>The construct or flag, as a diagnostic names it after "a regular expression with": <c>the flag g</c>, <c>a backreference</c>.</returns>
  public static string? Refusal(string pattern, string flags) {
    try {
      ToDotNet(pattern, flags);
      return null;
    } catch (ArgumentException refused) {
      return refused.Message;
    }
  }

  /// <summary>The pattern in the syntax of .NET that, compiled with <see cref="Options"/>, matches exactly what the ECMAScript pattern matches.</summary>
  /// <param name="pattern">The pattern, as ECMAScript writes it between the slashes.</param>
  /// <param name="flags">The flags.</param>
  /// <returns>The .NET pattern.</returns>
  /// <exception cref="ArgumentException">The pattern or a flag is outside the subset; the message names it.</exception>
  public static string ToDotNet(string pattern, string flags) => Write(Parse(pattern, flags), Dialect.DotNet);

  /// <summary>The pattern in the syntax of Python's <c>re</c> module that matches on UTF-16 code-unit strings exactly what the ECMAScript pattern matches.</summary>
  /// <param name="pattern">The pattern, as ECMAScript writes it between the slashes.</param>
  /// <param name="flags">The flags.</param>
  /// <returns>The Python <c>re</c> pattern.</returns>
  /// <exception cref="ArgumentException">The pattern or a flag is outside the subset; the message names it.</exception>
  public static string ToPython(string pattern, string flags) => Write(Parse(pattern, flags), Dialect.Python);

  /// <summary>
  /// The pattern in Perl's syntax that matches exactly what ECMAScript matches on the same string of
  /// UTF-16 code units, each a character of the Perl string: every set written out as code units
  /// <c>\x{HHHH}</c>, the end <c>\z</c>.
  /// </summary>
  /// <param name="pattern">The pattern.</param>
  /// <param name="flags">The flags.</param>
  /// <returns>The Perl pattern, for <c>qr/.../</c> without modifiers.</returns>
  /// <exception cref="ArgumentException">The pattern or a flag is outside the subset; the message names it.</exception>
  public static string ToPerl(string pattern, string flags) => Write(Parse(pattern, flags), Dialect.Perl);

  /// <summary>
  /// The pattern in ECMAScript's own syntax without flags that matches on code units what the pattern
  /// matches under its flags: every set written out as code units <c>\uHHHH</c>, so that a level of
  /// ECMAScript without the flag <c>u</c> or property escapes reads it alike.
  /// </summary>
  /// <param name="pattern">The pattern.</param>
  /// <param name="flags">The flags.</param>
  /// <returns>The pattern, for a literal without flags.</returns>
  /// <exception cref="ArgumentException">The pattern or a flag is outside the subset; the message names it.</exception>
  public static string ToEcmaScript(string pattern, string flags) => Write(Parse(pattern, flags), Dialect.EcmaScript);

  private enum Dialect { DotNet, Python, Perl, EcmaScript }

  /// <summary>A compiled Thompson NFA bytecode program for a regular expression in the subset: instructions and inclusive UTF-16 code-unit ranges.</summary>
  /// <param name="Instructions">Opcodes: 0 Match, 1 Start (<c>^</c>), 2 End (<c>$</c>), 3 Class (<c>First..Second</c> into <paramref name="Ranges"/>), 4 Jump (<c>First</c>), 5 Split (<c>First</c>, <c>Second</c>).</param>
  /// <param name="Ranges">Inclusive <c>(Low, High)</c> UTF-16 code-unit ranges referenced by Class instructions.</param>
  public sealed record RegexProgram(IReadOnlyList<(byte Op, int First, int Second)> Instructions, IReadOnlyList<(ushort Low, ushort High)> Ranges);

  /// <summary>
  /// Compiles an ECMAScript pattern in the subset into a Thompson NFA bytecode program over UTF-16
  /// code units, or returns <see langword="null"/> when expanding its repetitions would exceed
  /// <paramref name="maxInstructions"/>.
  /// </summary>
  /// <param name="pattern">The pattern, as ECMAScript writes it between the slashes.</param>
  /// <param name="flags">The flags.</param>
  /// <param name="maxInstructions">Maximum number of NFA instructions admitted.</param>
  /// <returns>The compiled program, or <see langword="null"/> if it exceeds <paramref name="maxInstructions"/>.</returns>
  /// <exception cref="ArgumentException">The pattern or a flag is outside the subset; the message names it.</exception>
  public static RegexProgram? ToProgram(string pattern, string flags, int maxInstructions = 4096)
    => new ProgramCompiler(maxInstructions).Compile(Parse(pattern, flags));

  /// <summary>
  /// The code units a pattern matches when every match is one of them or a run of them (#2473): a
  /// class or a character, alone, in a group, or under a quantifier that takes exactly one unit
  /// (<c>{1}</c>, a lazy <c>+?</c>) or as many as follow (a greedy <c>+</c>, <c>{1,}</c>). A replacement
  /// over such a pattern is a walk over the code units, which every backend writes without a regular
  /// expression engine.
  /// </summary>
  /// <param name="pattern">The pattern, as ECMAScript writes it between the slashes.</param>
  /// <param name="flags">The flags, without <c>g</c>.</param>
  /// <returns>The sorted ranges of the units and whether a run of them is one match; <see langword="null"/> for any other pattern.</returns>
  /// <exception cref="ArgumentException">The pattern or a flag is outside the subset; the message names it.</exception>
  public static (IReadOnlyList<(char First, char Last)> Ranges, bool Run)? UnitClass(string pattern, string flags) {
    static Node Bare(Node node) {
      while (node is SequenceNode { Items.Count: 1 } or GroupNode)
        node = node is SequenceNode sequence ? sequence.Items[0] : ((GroupNode)node).Inner;
      return node;
    }

    return Bare(Parse(pattern, flags)) switch {
      CharsetNode charset => (charset.Units.Ranges, false),
      QuantifiedNode { Min: 1 } quantified when Bare(quantified.Inner) is CharsetNode charset
        && (quantified.Max == 1 || quantified.Raw.EndsWith('?')) => (charset.Units.Ranges, false),
      QuantifiedNode { Min: 1, Max: null } quantified when Bare(quantified.Inner) is CharsetNode charset => (charset.Units.Ranges, true),
      _ => null
    };
  }

  /// <summary>
  /// The atoms of a pattern anchored at one end whose match a walk finds without going back (#2854): <c>^</c> followed by classes
  /// or characters, each greedy with a count, as <c>^perk[-_]?</c>, or one such atom followed by <c>$</c>, as <c>=+$</c>. An atom
  /// whose count varies takes no code unit an atom after it takes, so taking as many as it may is the match ECMA-262 finds.
  /// </summary>
  /// <param name="pattern">The pattern, as ECMAScript writes it between the slashes.</param>
  /// <param name="flags">The flags, without <c>g</c>.</param>
  /// <returns>Whether the pattern is anchored at the end, and its atoms in order; <see langword="null"/> for any other pattern.</returns>
  /// <exception cref="ArgumentException">The pattern or a flag is outside the subset; the message names it.</exception>
  public static (bool AtEnd, IReadOnlyList<(IReadOnlyList<(char First, char Last)> Ranges, int Min, int? Max)> Atoms)? Anchored(string pattern, string flags) {
    static Node Bare(Node node) {
      while (node is SequenceNode { Items.Count: 1 } or GroupNode)
        node = node is SequenceNode sequence ? sequence.Items[0] : ((GroupNode)node).Inner;
      return node;
    }

    static (IReadOnlyList<(char First, char Last)> Ranges, int Min, int? Max)? Atom(Node node) => Bare(node) switch {
      CharsetNode charset => (charset.Units.Ranges, 1, 1),
      QuantifiedNode quantified when Bare(quantified.Inner) is CharsetNode charset && (quantified.Raw.Length == 1 || !quantified.Raw.EndsWith('?'))
        => (charset.Units.Ranges, quantified.Min, quantified.Max),
      _ => null
    };

    if (Parse(pattern, flags) is not SequenceNode { Items: var items } || items.Count < 2)
      return null;

    var atEnd = items[^1] is AnchorNode { IsEnd: true };
    if (!atEnd && items[0] is not AnchorNode { IsEnd: false })
      return null;

    var atoms = new List<(IReadOnlyList<(char First, char Last)> Ranges, int Min, int? Max)>();
    foreach (var item in atEnd ? items.Take(items.Count - 1) : items.Skip(1))
      if (Atom(item) is { } atom)
        atoms.Add(atom);
      else
        return null;

    if (atEnd && atoms.Count != 1)
      return null;

    static bool Overlap(IReadOnlyList<(char First, char Last)> left, IReadOnlyList<(char First, char Last)> right)
      => left.Any(one => right.Any(other => one.First <= other.Last && other.First <= one.Last));

    for (var index = 0; index < atoms.Count; ++index)
      if (atoms[index].Min != atoms[index].Max && atoms.Skip(index + 1).Any(later => Overlap(atoms[index].Ranges, later.Ranges)))
        return null;

    return (atEnd, atoms);
  }

  private static Node Parse(string pattern, string flags) {
    var (ignoreCase, unicode) = (false, false);
    foreach (var flag in flags)
      if (flag == 'i' && !ignoreCase)
        ignoreCase = true;
      else if (flag == 'u' && !unicode)
        unicode = true;
      else
        throw new ArgumentException($"the flag {flag}");

    if (ignoreCase && unicode)
      throw new ArgumentException("the flags i and u together");

    return new Converter(pattern, ignoreCase, unicode).Run();
  }

  /// <summary>ECMA-262's <c>RegExp.prototype.test</c>: whether the pattern matches anywhere in the subject.</summary>
  /// <param name="subject">The string tested.</param>
  /// <param name="pattern">The pattern.</param>
  /// <param name="flags">The flags.</param>
  /// <returns>Whether it matches.</returns>
  /// <exception cref="ArgumentException">The pattern or a flag is outside the subset.</exception>
  public static bool Test(string subject, string pattern, string flags)
    => _compiled.GetOrAdd((pattern, flags), key => new Regex(ToDotNet(key.Pattern, key.Flags), Options)).IsMatch(subject);

  /// <summary>Evaluates a node of a well-typed module on the values of its arguments, as the interpreter carries them.</summary>
  internal static object Evaluate(object[] arguments) => Test((string)arguments[0], (string)arguments[1], (string)arguments[2]);

  /// <summary>
  /// A set of code points, as sorted ranges that neither overlap nor touch: of UTF-16 code units without
  /// the flag <c>u</c>, where no member is above U+FFFF, and of code points under it.
  /// </summary>
  private sealed class Units {

    private readonly List<(int First, int Last)> _ranges = [];

    public static Units Of(params (int First, int Last)[] ranges) {
      var units = new Units();
      foreach (var (first, last) in ranges)
        units.Add(first, last);

      return units;
    }

    public static Units Single(int unit) => Of((unit, unit));

    /// <summary>The ranges as code units, of a set that holds none above U+FFFF.</summary>
    public IReadOnlyList<(char First, char Last)> Ranges => [.. this._ranges.Select(range => ((char)range.First, (char)range.Last))];

    /// <summary>The ranges as code points.</summary>
    public IReadOnlyList<(int First, int Last)> Points => this._ranges;

    /// <summary>Whether the set holds the one code point it is made of, and which.</summary>
    public bool IsSingle(out int point) {
      point = this._ranges is [var (first, last)] && first == last ? first : -1;
      return point >= 0;
    }

    public void Add(int first, int last) {
      var ranges = this._ranges.Append((First: first, Last: last)).OrderBy(range => range.First).ToList();
      this._ranges.Clear();
      foreach (var range in ranges)
        if (this._ranges.Count > 0 && range.First <= this._ranges[^1].Last + 1)
          this._ranges[^1] = (this._ranges[^1].First, Math.Max(this._ranges[^1].Last, range.Last));
        else
          this._ranges.Add(range);
    }

    public void Add(Units other) {
      foreach (var (first, last) in other._ranges)
        this.Add(first, last);
    }

    /// <summary>The members of the set between two code points.</summary>
    public Units Within(int low, int high) {
      var within = new Units();
      foreach (var (first, last) in this._ranges)
        if (first <= high && last >= low)
          within._ranges.Add((Math.Max(first, low), Math.Min(last, high)));

      return within;
    }

    /// <summary>The code points up to a largest one that the set does not hold.</summary>
    public Units Complement(int max) {
      var complement = new Units();
      var next = 0;
      foreach (var (first, last) in this._ranges) {
        if (first > next)
          complement._ranges.Add((next, first - 1));

        next = last + 1;
      }

      if (next <= max)
        complement._ranges.Add((next, max));

      return complement;
    }

    /// <summary>The set with the other case of each ASCII letter it holds.</summary>
    public Units BothCases() {
      var both = new Units();
      both.Add(this);
      foreach (var (first, last) in this._ranges)
        foreach (var (low, high, other) in new[] { ('A', 'Z', 'a' - 'A'), ('a', 'z', 'A' - 'a') })
          if (first <= high && last >= low)
            both.Add(Math.Max(first, low) + other, Math.Min(last, high) + other);

      return both;
    }

  }

  private abstract record Node;
  private sealed record AnchorNode(bool IsEnd) : Node;
  private sealed record CharsetNode(Units Units) : Node;
  private sealed record SequenceNode(IReadOnlyList<Node> Items) : Node;
  private sealed record AlternationNode(IReadOnlyList<Node> Branches) : Node;
  private sealed record GroupNode(Node Inner, bool Capturing) : Node;
  private sealed record QuantifiedNode(Node Inner, string Raw, int Min, int? Max) : Node;

  /// <summary>Writes a parsed regular expression in .NET's, Python's <c>re</c> or Perl's syntax.</summary>
  private static string Write(Node root, Dialect dialect) {
    var written = new StringBuilder();
    void Emit(Node node) {
      switch (node) {
        case AnchorNode anchor:
          written.Append(anchor.IsEnd ? dialect switch { Dialect.Python => @"\Z", Dialect.EcmaScript => "$", _ => @"\z" } : "^");
          break;
        case CharsetNode charset:
          WriteUnits(charset.Units, written, dialect);
          break;
        case SequenceNode sequence:
          foreach (var item in sequence.Items)
            Emit(item);
          break;
        case AlternationNode alternation:
          for (var index = 0; index < alternation.Branches.Count; ++index) {
            if (index > 0)
              written.Append('|');

            Emit(alternation.Branches[index]);
          }
          break;
        case GroupNode group:
          written.Append(group.Capturing ? "(" : "(?:");
          Emit(group.Inner);
          written.Append(')');
          break;
        case QuantifiedNode quantified:
          Emit(quantified.Inner);
          written.Append(quantified.Raw);
          break;
      }
    }

    Emit(root);
    return written.ToString();
  }

  /// <summary>A set as a character class, escaping every character that is not an ASCII letter, digit or underscore.</summary>
  private static void WriteUnits(Units units, StringBuilder written, Dialect dialect) {
    string Unit(char unit) => char.IsAsciiLetterOrDigit(unit) || unit == '_' ? unit.ToString()
      : dialect switch {
        Dialect.Python => unit <= 0x7F ? $"\\x{(int)unit:X2}" : char.IsSurrogate(unit) ? $"\\u{(int)unit:X4}" : unit.ToString(),
        Dialect.Perl => $"\\x{{{(int)unit:X4}}}",
        _ => $"\\u{(int)unit:X4}"
      };
    if (units.Ranges is [var (single, end)] && single == end) {
      written.Append(Unit(single));
      return;
    }

    if (units.Ranges.Count == 0) {
      // A class that matches nothing; neither .NET nor Python has an empty class.
      written.Append(dialect is Dialect.DotNet or Dialect.EcmaScript ? @"[^\u0000-\uFFFF]" : "(?!)");
      return;
    }

    written.Append('[');
    foreach (var (first, last) in units.Ranges) {
      written.Append(Unit(first));
      if (last > first)
        written.Append(last > first + 1 ? "-" : "").Append(Unit(last));
    }

    written.Append(']');
  }

  /// <summary>Compiles a parsed regular expression into Thompson NFA instructions and inclusive UTF-16 ranges.</summary>
  private sealed class ProgramCompiler(int maxInstructions) {

    private readonly List<(byte Op, int First, int Second)> _ops = [];
    private readonly List<(ushort Low, ushort High)> _ranges = [];

    public RegexProgram? Compile(Node root) {
      if (!this.Emit(root) || this._ops.Count >= maxInstructions)
        return null;

      this._ops.Add((0, 0, 0));
      return new RegexProgram(this._ops, this._ranges);
    }

    private bool Emit(Node node) {
      if (this._ops.Count >= maxInstructions)
        return false;

      switch (node) {
        case AnchorNode anchor:
          this._ops.Add((anchor.IsEnd ? (byte)2 : (byte)1, 0, 0));
          return true;
        case CharsetNode charset:
          var start = this._ranges.Count;
          foreach (var (first, last) in charset.Units.Ranges)
            this._ranges.Add((first, last));

          this._ops.Add((3, start, this._ranges.Count));
          return true;
        case SequenceNode sequence:
          foreach (var item in sequence.Items)
            if (!this.Emit(item))
              return false;

          return true;
        case GroupNode group:
          return this.Emit(group.Inner);
        case AlternationNode alternation: {
          var jumps = new List<int>();
          for (var index = 0; index < alternation.Branches.Count; ++index) {
            var split = -1;
            if (index + 1 < alternation.Branches.Count) {
              split = this._ops.Count;
              this._ops.Add((5, split + 1, 0));
            }

            if (!this.Emit(alternation.Branches[index]))
              return false;

            if (index + 1 < alternation.Branches.Count) {
              jumps.Add(this._ops.Count);
              this._ops.Add((4, 0, 0));
              this._ops[split] = (5, split + 1, this._ops.Count);
            }
          }

          var end = this._ops.Count;
          foreach (var jump in jumps)
            this._ops[jump] = (4, end, 0);

          return true;
        }
        default: {
          var quantified = (QuantifiedNode)node;
          for (var copy = 0; copy < quantified.Min; ++copy) {
            var before = this._ops.Count;
            if (!this.Emit(quantified.Inner))
              return false;
            if (this._ops.Count == before)
              break;
          }

          if (quantified.Max is null) {
            var loop = this._ops.Count;
            this._ops.Add((5, loop + 1, 0));
            if (!this.Emit(quantified.Inner))
              return false;

            this._ops.Add((4, loop, 0));
            this._ops[loop] = (5, loop + 1, this._ops.Count);
            return this._ops.Count < maxInstructions;
          }

          for (var copy = quantified.Min; copy < quantified.Max.Value; ++copy) {
            var split = this._ops.Count;
            this._ops.Add((5, split + 1, 0));
            var before = this._ops.Count;
            if (!this.Emit(quantified.Inner))
              return false;

            this._ops[split] = (5, split + 1, this._ops.Count);
            if (this._ops.Count == before)
              break;
          }

          return true;
        }
      }
    }

  }

  /// <summary>
  /// A reader of an ECMAScript pattern. Under the flag <c>u</c> its sets are of code points: the part
  /// below U+10000 a class of code units, each code point above the pair of its surrogates, and a set
  /// that takes a lone surrogate - <c>.</c>, <c>\D</c>, a negated class - refused, because a pattern of
  /// code units cannot tell a lone surrogate from half of a pair.
  /// </summary>
  private sealed class Converter(string pattern, bool ignoreCase, bool unicode) {

    private const int FirstSupplementary = 0x10000;

    private static readonly Units _digits = Units.Of(('0', '9'));
    private static readonly Units _word = Units.Of(('0', '9'), ('A', 'Z'), ('_', '_'), ('a', 'z'));
    private static readonly Units _space = Spaces();
    private static readonly Units _terminators = Units.Of(('\n', '\n'), ('\r', '\r'), ('\u2028', '\u2029'));

    /// <summary>
    /// General_Category Letter (Lu, Ll, Lt, Lm, Lo) of the Unicode Character Database 16.0.0, the version
    /// of the case mappings of <see cref="IrCaseMapping"/>, written as ranges by
    /// <c>Polypiler.Core.Frontends.Python/Syntax/Unicode/generate.py</c>.
    /// </summary>
    private static readonly Lazy<Units> _letters = new(() => {
      using var stream = typeof(RegexOperations).Assembly.GetManifestResourceStream("Polypiler.Core.IR.String.Unicode.categories.txt.gz")!;
      using var unzipped = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress);
      using var reader = new System.IO.StreamReader(unzipped, Encoding.UTF8);
      var letters = new Units();
      while (reader.ReadLine() is { } line) {
        var parts = line.Split(' ');
        letters.Add(int.Parse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture), int.Parse(parts[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
      }

      return letters;
    });

    private int _at;

    /// <summary>The largest member of a set: the last code unit, or under the flag <c>u</c> the last code point.</summary>
    private int Max => unicode ? 0x10FFFF : char.MaxValue;

    public Node Run() {
      var node = this.Disjunction();
      if (this._at < pattern.Length)
        throw new ArgumentException("an unmatched )");

      return node;
    }

    private static Units Spaces() {
      var units = new Units();
      foreach (var unit in StringOperations.EcmaWhitespace)
        units.Add(unit, unit);

      return units;
    }

    private bool At(char unit) => this._at < pattern.Length && pattern[this._at] == unit;

    private Node Disjunction() {
      var first = this.Alternative();
      if (!this.At('|'))
        return first;

      var branches = new List<Node> { first };
      while (this.At('|')) {
        ++this._at;
        branches.Add(this.Alternative());
      }

      return new AlternationNode(branches);
    }

    private Node Alternative() {
      var items = new List<Node>();
      while (this._at < pattern.Length && pattern[this._at] is not ('|' or ')'))
        items.Add(this.Term());

      return items.Count == 1 ? items[0] : new SequenceNode(items);
    }

    private Node Term() {
      var unit = pattern[this._at++];
      Node atom;
      switch (unit) {
        case '^':
          return new AnchorNode(false);
        case '$':
          return new AnchorNode(true);
        case '(':
          atom = this.Group();
          break;
        case '.':
          atom = this.Atom(_terminators.Complement(this.Max));
          break;
        case '[':
          atom = this.Atom(this.Class());
          break;
        case '\\':
          atom = this.Atom(this.Escape(false));
          break;
        case '*' or '+' or '?' or '{':
          throw new ArgumentException($"a quantifier {unit} without anything to repeat");
        default:
          atom = this.Atom(this.Literal(this.Point(unit)));
          break;
      }

      return this.Quantifier(atom);
    }

    /// <summary>
    /// The node of a set: its class without the flag <c>u</c>; under it the class of its members below
    /// U+10000 and the pairs of surrogates of those above, as one group when there are pairs.
    /// </summary>
    private Node Atom(Units set) {
      if (!unicode)
        return new CharsetNode(set);
      if (set.Within(0xD800, 0xDFFF).Points.Count > 0)
        throw new ArgumentException("the flag u and a set that takes a lone surrogate");

      var basic = set.Within(0, char.MaxValue);
      var pairs = Pairs(set.Within(FirstSupplementary, this.Max));
      if (pairs.Count == 0)
        return new CharsetNode(basic);

      List<Node> branches = basic.Points.Count > 0 ? [new CharsetNode(basic), .. pairs] : pairs;
      return new GroupNode(branches.Count == 1 ? branches[0] : new AlternationNode(branches), false);
    }

    /// <summary>The code points above U+FFFF as pairs of a class of high surrogates and a class of low ones, consecutive high surrogates of the same low ones in one pair.</summary>
    private static List<Node> Pairs(Units supplementary) {
      static int High(int point) => 0xD800 + ((point - FirstSupplementary) >> 10);
      static int Low(int point) => 0xDC00 + ((point - FirstSupplementary) & 0x3FF);

      var lows = new SortedDictionary<int, Units>();
      foreach (var (first, last) in supplementary.Points)
        for (var high = High(first); high <= High(last); ++high) {
          if (!lows.TryGetValue(high, out var units))
            lows[high] = units = new Units();

          units.Add(high == High(first) ? Low(first) : 0xDC00, high == High(last) ? Low(last) : 0xDFFF);
        }

      var pairs = new List<Node>();
      var run = new List<(int High, Units Lows)>();
      void Flush() {
        if (run.Count > 0)
          pairs.Add(new SequenceNode([new CharsetNode(Units.Of((run[0].High, run[^1].High))), new CharsetNode(run[0].Lows)]));

        run.Clear();
      }

      foreach (var (high, units) in lows) {
        if (run.Count > 0 && (run[^1].High + 1 != high || !run[^1].Lows.Points.SequenceEqual(units.Points)))
          Flush();

        run.Add((high, units));
      }

      Flush();
      return pairs;
    }

    /// <summary>A character of the pattern itself: under the flag <c>u</c> a pair of surrogates is the one code point it encodes.</summary>
    private int Point(char unit) {
      if (unicode && char.IsHighSurrogate(unit) && this._at < pattern.Length && char.IsLowSurrogate(pattern[this._at]))
        return char.ConvertToUtf32(unit, pattern[this._at++]);

      return unit;
    }

    private Node Group() {
      var capturing = true;
      if (this.At('?')) {
        if (this._at + 1 >= pattern.Length)
          throw new ArgumentException("an unclosed (");

        var kind = pattern[this._at + 1];
        var what = kind switch {
          ':' => null,
          '=' or '!' => "a lookahead",
          '<' when this._at + 2 < pattern.Length && pattern[this._at + 2] is '=' or '!' => "a lookbehind",
          '<' => "a named group",
          _ => "a group (?" + kind
        };
        if (what is not null)
          throw new ArgumentException(what);

        this._at += 2;
        capturing = false;
      }

      var inner = this.Disjunction();
      if (!this.At(')'))
        throw new ArgumentException("an unclosed (");

      ++this._at;
      return new GroupNode(inner, capturing);
    }

    private Node Quantifier(Node atom) {
      if (this._at >= pattern.Length)
        return atom;

      var start = this._at;
      int min;
      int? max;
      switch (pattern[this._at]) {
        case '*':
          ++this._at;
          (min, max) = (0, null);
          break;
        case '+':
          ++this._at;
          (min, max) = (1, null);
          break;
        case '?':
          ++this._at;
          (min, max) = (0, 1);
          break;
        case '{':
          var close = pattern.IndexOf('}', this._at);
          var bounds = close < 0 ? null : pattern[(this._at + 1)..close].Split(',');
          var most = 0;
          if (bounds is null || bounds.Length > 2 || !Count(bounds[0], out min)
            || (bounds.Length == 2 && bounds[1].Length > 0 && (!Count(bounds[1], out most) || most < min)))
            throw new ArgumentException("a { that starts no quantifier");

          max = bounds.Length == 1 ? min : bounds[1].Length == 0 ? null : most;
          this._at = close + 1;
          break;
        default:
          return atom;
      }

      if (this.At('?'))
        ++this._at;

      return new QuantifiedNode(atom, pattern[start..this._at], min, max);
    }

    private static bool Count(string digits, out int count) {
      count = 0;
      return digits.Length > 0 && digits.All(char.IsAsciiDigit) && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out count);
    }

    /// <summary>A character of the pattern itself, with its other case under the flag <c>i</c>.</summary>
    private Units Literal(int unit) {
      if (ignoreCase && unit > 0x7F)
        throw new ArgumentException($"the flag i and the character U+{(int)unit:X4} outside ASCII");

      var units = Units.Single(unit);
      return ignoreCase ? units.BothCases() : units;
    }

    /// <summary>A class: its members, each range and character with its other case under <c>i</c>, then the complement where it is negated.</summary>
    private Units Class() {
      var negated = this.At('^');
      if (negated)
        ++this._at;

      var members = new Units();
      while (!this.At(']')) {
        if (this._at >= pattern.Length)
          throw new ArgumentException("an unclosed [");

        var first = this.ClassAtom();
        if (!this.At('-') || this._at + 1 >= pattern.Length || pattern[this._at + 1] == ']') {
          members.Add(first.IsSingle(out var unit) ? this.Literal(unit, unit) : first);
          continue;
        }

        ++this._at;
        var last = this.ClassAtom();
        if (!first.IsSingle(out var low) || !last.IsSingle(out var high))
          throw new ArgumentException("a range of a class escape");
        if (high < low)
          throw new ArgumentException("a range out of order");

        members.Add(this.Literal(low, high));
      }

      ++this._at;
      return negated ? members.Complement(this.Max) : members;
    }

    /// <summary>A range of the pattern's own characters, with the other case under the flag <c>i</c>.</summary>
    private Units Literal(int first, int last) {
      if (ignoreCase && last > 0x7F)
        throw new ArgumentException($"the flag i and the character U+{(int)last:X4} outside ASCII");

      var units = Units.Of((first, last));
      return ignoreCase ? units.BothCases() : units;
    }

    /// <summary>One member of a class: a character, or the set of a class escape, which always holds more than one.</summary>
    private Units ClassAtom() {
      var unit = pattern[this._at++];
      if (unit != '\\')
        return Units.Single(this.Point(unit));

      if (this.At('b')) {
        ++this._at;
        return Units.Single('\b');
      }

      return this.Escape(true);
    }

    /// <summary>An escape behind its backslash: a class escape as its set, any other as its character - the case of the pattern's own characters added under <c>i</c> outside a class only, where a class adds it itself.</summary>
    private Units Escape(bool inClass) {
      if (this._at >= pattern.Length)
        throw new ArgumentException("a \\ at the end");

      var unit = pattern[this._at++];
      Units Character(int value) => inClass ? Units.Single(value) : this.Literal(value);
      switch (unit) {
        case 'd':
          return _digits;
        case 'D':
          return _digits.Complement(this.Max);
        case 'w':
          return _word;
        case 'W':
          return _word.Complement(this.Max);
        case 's':
          return _space;
        case 'S':
          return _space.Complement(this.Max);
        case 't':
          return Character('\t');
        case 'n':
          return Character('\n');
        case 'v':
          return Character('\v');
        case 'f':
          return Character('\f');
        case 'r':
          return Character('\r');
        case '0' when !(this._at < pattern.Length && char.IsAsciiDigit(pattern[this._at])):
          return Character('\0');
        case >= '0' and <= '9':
          throw new ArgumentException(unit == '0' || inClass ? "an octal escape" : "a backreference");
        case 'x':
          return Character(this.Hex(2, unit));
        case 'u' when unicode && this.At('{'):
          return Character(this.Braced());
        case 'u':
          return Character(this.Surrogates(this.Hex(4, unit)));
        case 'c' when this._at < pattern.Length && char.IsAsciiLetter(pattern[this._at]):
          return Character((char)(pattern[this._at++] % 32));
        case 'b' or 'B':
          throw new ArgumentException($"a word boundary \\{unit}");
        case 'k':
          throw new ArgumentException("a named backreference");
        case 'p' or 'P' when unicode:
          return this.Property(unit == 'P');
        case 'p' or 'P':
          throw new ArgumentException($"a property escape \\{unit}");
        case var letter when char.IsAsciiLetterOrDigit(letter):
          throw new ArgumentException($"the escape \\{letter}");
        default:
          return Character(unit);
      }
    }

    private int Hex(int digits, char escape) {
      if (this._at + digits > pattern.Length || !pattern.AsSpan(this._at, digits).ToString().All(char.IsAsciiHexDigit))
        throw new ArgumentException($"an escape \\{escape} without {digits} hexadecimal digits");

      var value = int.Parse(pattern.AsSpan(this._at, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
      this._at += digits;
      return value;
    }

    /// <summary>Under the flag <c>u</c>, <c>\uHHHH\uHHHH</c> of a high and a low surrogate is the one code point they encode; any other escape the code unit it names.</summary>
    private int Surrogates(int high) {
      if (!unicode || !char.IsHighSurrogate((char)high) || this._at + 6 > pattern.Length || pattern[this._at] != '\\' || pattern[this._at + 1] != 'u'
        || !int.TryParse(pattern.AsSpan(this._at + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var low) || !char.IsLowSurrogate((char)low))
        return high;

      this._at += 6;
      return char.ConvertToUtf32((char)high, (char)low);
    }

    /// <summary>The code point of <c>\u{H...}</c> under the flag <c>u</c>.</summary>
    private int Braced() {
      var close = pattern.IndexOf('}', this._at);
      var digits = close < 0 ? "" : pattern[(this._at + 1)..close];
      var significant = digits.TrimStart('0');
      var point = digits.Length > 0 && digits.All(char.IsAsciiHexDigit) && significant.Length <= 6
        ? int.Parse("0" + significant, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) : -1;
      if (point is < 0 or > 0x10FFFF)
        throw new ArgumentException("an escape \\u{...} that names no code point");

      this._at = close + 1;
      return point;
    }

    /// <summary>A property escape <c>\p{...}</c> under the flag <c>u</c>, or its complement <c>\P{...}</c>: General_Category Letter, in each spelling ECMA-262 takes (§22.2.2.9).</summary>
    private Units Property(bool negated) {
      var escape = negated ? 'P' : 'p';
      var close = this.At('{') ? pattern.IndexOf('}', this._at) : -1;
      if (close < 0)
        throw new ArgumentException($"a property escape \\{escape} without its name");

      var name = pattern[(this._at + 1)..close];
      if (name is not ("L" or "Letter" or "gc=L" or "gc=Letter" or "General_Category=L" or "General_Category=Letter"))
        throw new ArgumentException($"the property escape \\{escape}{{{name}}}");

      this._at = close + 1;
      return negated ? _letters.Value.Complement(this.Max) : _letters.Value;
    }

  }

}
