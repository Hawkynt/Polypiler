using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>How often <c>regexp</c> lets a pattern repeat a part, nested repetitions multiplied.</summary>
    private const int MostRepetitions = 1000;

    /// <summary>What <see cref="GoHelpers.SplitPairs"/> adds to each half of a surrogate pair: the sums are the code points of characters its result has no other of.</summary>
    private const int HalvesOffset = 0x100000;

    /// <summary>The variables of the patterns the package tests, by pattern and flags, and whether the text is split for them; the name is <see langword="null"/> of a pattern that is refused.</summary>
    private readonly Dictionary<(string Pattern, string Flags), (string? Name, bool Splits)> _patterns = [];

    /// <summary>The declarations of <see cref="_patterns"/>, in the order of their first use.</summary>
    private readonly List<GoDecl> _patternDeclarations = [];

    /// <summary>
    /// A test of a regular expression (#2994): <c>MatchString</c> of a pattern of Go's <c>regexp</c>,
    /// compiled once, when the package is loaded. A pattern of halves of surrogate pairs tests the text
    /// <see cref="GoHelpers.SplitPairs"/> makes (#4689).
    /// </summary>
    private GoExpr RegexTest(IrIntrinsic intrinsic) {
      var key = RegexOperations.Of(intrinsic);
      if (!this._patterns.TryGetValue(key, out var known)) {
        if (this.PatternOf(key.Pattern, key.Flags) is var (pattern, splits)) {
          var name = this.TakeHelper("plyPattern");
          this._patternDeclarations.Add(new GoVarDecl(new GoValueSpec([name], null, [Call(Member("regexp", "MustCompile"), new GoString(pattern))])));
          known = (name, splits);
        }

        this._patterns[key] = known;
      }

      var subject = this.Expression(intrinsic.Arguments[0]);
      if (known.Name is null)
        return Name("false");

      return Call(new GoSelector(Name(known.Name), "MatchString"), known.Splits ? this.CallHelper(GoHelpers.SplitPairs, IrType.String, subject) : subject) with { Type = IrType.Bool };
    }

    /// <summary>The spans of the first match of a pattern the program makes (#4557): <see cref="GoHelpers.RegexExec"/> with what it needs.</summary>
    private GoCall RegexExec(IrIntrinsic intrinsic) {
      foreach (var name in new[] { GoHelpers.Regexes, GoHelpers.Regex, GoHelpers.RegexStep, GoHelpers.RegexUndo })
        this.Helper(name);

      return this.CallHelper(GoHelpers.RegexExec, intrinsic.Type, this.Operands(intrinsic.Arguments));
    }

    /// <summary>
    /// The pattern in the syntax of Go's <c>regexp</c>, which matches code points where ECMA-262 matches
    /// code units. Both find a match in the same texts where no set of the pattern holds a surrogate: then no
    /// match touches a character above U+FFFF. They do as well where the whole pattern is one set with every
    /// surrogate, or a run of one: such a character is then in the set, as each half of it is. Any other
    /// pattern is one of a text whose pairs are split, with the halves its sets name moved as
    /// <see cref="GoHelpers.SplitPairs"/> moves them (#4689). <see langword="null"/> after refusing a pattern.
    /// </summary>
    private (string Pattern, bool Splits)? PatternOf(string pattern, string flags) {
      static bool Touches((ushort Low, ushort High) range) => range is { Low: <= 0xDFFF, High: >= 0xD800 };
      if (RegexOperations.ToProgram(pattern, flags) is not { } program) {
        this.Refuse(InexpressibleDescriptor, "a regular expression with too many states cannot be written for Go's regexp");
        return null;
      }

      var splits = program.Ranges.Any(Touches);
      if (splits && RegexOperations.UnitClass(pattern, flags) is { } set && program.Ranges.Where(Touches).All(range => range is { Low: <= 0xD800, High: >= 0xDFFF }))
        return ("[" + string.Concat(set.Ranges.Select(range => Character(range.First) + (range.First == range.Last ? "" : "-" + Character(range.Last)))) + "\\x{10000}-\\x{10FFFF}]", false);

      var text = RegexOperations.ToPerl(pattern, flags);
      if (Repetitions(text) <= MostRepetitions)
        return (_perl.Replace(splits ? _surrogates.Replace(text, Moved) : text, InGo), splits);

      this.Refuse(InexpressibleDescriptor, $"a regular expression that repeats a part more than {MostRepetitions} times cannot be written for Go's regexp");
      return null;
    }

    /// <summary>The most often a pattern of <see cref="RegexOperations.ToPerl"/> repeats one of its parts by a counted repetition, those around it multiplied.</summary>
    private static long Repetitions(string pattern) {
      var most = new Stack<long>([1]);
      var last = 1L;
      foreach (Match token in _structure.Matches(pattern)) {
        if (token.Value is "(" or "(?:") {
          most.Push(1);
          last = 1;
          continue;
        }

        if (token.Value == ")")
          last = most.Pop();
        else if (token.Groups[1].Success)
          last *= Math.Max(1, Math.Max(long.Parse(token.Groups[1].Value, CultureInfo.InvariantCulture), token.Groups[2].Success ? long.Parse(token.Groups[2].Value, CultureInfo.InvariantCulture) : 0));
        else
          last = 1;

        // More than the limit is as good as any number, and the product of deep nesting stays in range.
        last = Math.Min(last, int.MaxValue);
        most.Push(Math.Max(most.Pop(), last));
      }

      return most.Peek();
    }

    /// <summary>The groups, the counted repetitions and, as one token each, everything else of a pattern of <see cref="RegexOperations.ToPerl"/>, whose own brackets are all code units.</summary>
    private static readonly Regex _structure = new(@"\\x\{[0-9A-F]{4}\}|\(\?!\)|\((?:\?:)?|\)|\{([0-9]+)(?:,([0-9]+)?)?\}|[^*+?]", RegexOptions.CultureInvariant);

    /// <summary>What <see cref="RegexOperations.ToPerl"/> writes otherwise than Go: a code unit, the end, the empty set, and the leading zeros of a repetition.</summary>
    private static readonly Regex _perl = new(@"\\x\{([0-9A-F]{4})\}|\\z|\(\?!\)|(?<=[{,])0+(?=[0-9])", RegexOptions.CultureInvariant);

    /// <summary>A range of a set, or a code unit, of <see cref="RegexOperations.ToPerl"/>, which writes every "-" that is no range as a code unit.</summary>
    private static readonly Regex _surrogates = new(@"(\\x\{[0-9A-F]{4}\}|\w)-(\\x\{[0-9A-F]{4}\}|\w)|\\x\{D[89A-F][0-9A-F]{2}\}", RegexOptions.CultureInvariant);

    /// <summary>A range or a code unit with the halves of surrogate pairs in it moved to the code points <see cref="GoHelpers.SplitPairs"/> gives them; the units beside them stay.</summary>
    private static string Moved(Match match) {
      static int Unit(string text) => text.Length == 1 ? text[0] : int.Parse(text.AsSpan(3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
      static string Range(string first, string last) => first == last ? first : first + "-" + last;
      static string Written(int unit) => "\\x{" + unit.ToString("X4", CultureInfo.InvariantCulture) + "}";
      if (!match.Groups[1].Success)
        return Written(Unit(match.Value) + HalvesOffset);

      var (low, high) = (Unit(match.Groups[1].Value), Unit(match.Groups[2].Value));
      if (low > 0xDFFF || high < 0xD800)
        return match.Value;

      return (low < 0xD800 ? Range(match.Groups[1].Value, Written(0xD7FF)) : "")
        + Range(Written(Math.Max(low, 0xD800) + HalvesOffset), Written(Math.Min(high, 0xDFFF) + HalvesOffset))
        + (high > 0xDFFF ? Range(Written(0xE000), match.Groups[2].Value) : "");
    }

    private static string InGo(Match match) => match.Value switch {
      _ when match.Groups[1].Success => Character((char)int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)),
      "\\z" => "$",
      "(?!)" => "[^\\x00-\\x{10FFFF}]",
      _ => ""
    };

    /// <summary>A character of a pattern, inside a set or outside: itself where it is printable ASCII, behind a backslash where it means something.</summary>
    private static string Character(char unit) => unit switch {
      '\\' or '.' or '+' or '*' or '?' or '(' or ')' or '|' or '[' or ']' or '{' or '}' or '^' or '$' or '-' => "\\" + unit,
      >= ' ' and <= '~' => unit.ToString(),
      _ => "\\x{" + ((int)unit).ToString("X", CultureInfo.InvariantCulture) + "}"
    };

  }

}
