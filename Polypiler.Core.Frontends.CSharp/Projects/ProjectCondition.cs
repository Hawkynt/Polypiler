using System;
using System.Globalization;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The conditions of a project file that are evaluated: <c>==</c> and <c>!=</c> between texts with
/// properties, <c>and</c>, <c>or</c> and parentheses. Anything else is not guessed: it is not understood
/// where the value of the condition depends on it.
/// </summary>
internal sealed class ProjectCondition {

  private readonly string _text;
  private readonly Func<string, ProjectValue> _property;
  private int _position;

  private ProjectCondition(string text, Func<string, ProjectValue> property) => (this._text, this._property) = (text, property);

  /// <summary>Evaluates a condition.</summary>
  /// <param name="text">The condition.</param>
  /// <param name="property">The value of a property by its name.</param>
  /// <returns>Whether it holds, or <see langword="null"/> where that is not understood.</returns>
  public static bool? Holds(string text, Func<string, ProjectValue> property) {
    if (string.IsNullOrWhiteSpace(text))
      return true;

    var condition = new ProjectCondition(text, property);
    try {
      var holds = condition.Or();
      return condition.Next().Length == 0 ? holds : null;
    } catch (FormatException) {
      return null;
    }
  }

  // MSBuild does not evaluate the right side where the left one decides, so what is there need not be known.
  private bool? Or() {
    var holds = this.And();
    while (this.Takes("or")) {
      var right = this.And();
      holds = holds == true ? true : holds is null ? null : right;
    }

    return holds;
  }

  private bool? And() {
    var holds = this.Factor();
    while (this.Takes("and")) {
      var right = this.Factor();
      holds = holds == false ? false : holds is null ? null : right;
    }

    return holds;
  }

  private bool? Factor() {
    if (this.Takes("(")) {
      var inner = this.Or();
      return this.Takes(")") ? inner : throw new FormatException();
    }

    var left = this.Operand();
    var equal = this.Takes("==");
    if (!equal && !this.Takes("!="))
      return left.Unknown is null ? Truth(left.Text) : null;

    var right = this.Operand();
    return left.Unknown is not null || right.Unknown is not null ? null : AreEqual(left.Text, right.Text) == equal;
  }

  private ProjectValue Operand() {
    var token = this.Next();
    if (token.Length == 0 || token is "(" or ")" or "==" or "!=" || IsWord(token, "and") || IsWord(token, "or"))
      throw new FormatException();

    this._position += token.Length;
    if (token[0] == '\'')
      return ProjectText.Expand(token[1..^1], this._property);

    return token[0] != '$' && token.Contains('(') ? new("", token) : ProjectText.Expand(token, this._property);
  }

  private bool Takes(string token) {
    if (!IsWord(this.Next(), token))
      return false;

    this._position += token.Length;
    return true;
  }

  private static bool IsWord(string token, string word) => token.Equals(word, StringComparison.OrdinalIgnoreCase);

  /// <summary>The token at the position, which stays; empty at the end.</summary>
  private string Next() {
    while (this._position < this._text.Length && char.IsWhiteSpace(this._text[this._position]))
      ++this._position;

    var rest = this._text.AsSpan(this._position);
    if (rest.IsEmpty)
      return "";

    if (rest[0] is '(' or ')')
      return rest[..1].ToString();

    if (rest.StartsWith("==") || rest.StartsWith("!="))
      return rest[..2].ToString();

    if (rest[0] == '\'') {
      var end = rest[1..].IndexOf('\'');
      // A property function may have quotes of its own, as in '$([System.IO.File]::Exists('x'))'.
      if (rest[1..].StartsWith("$(") && ProjectText.Call(this._text, this._position + 1) is { } quoted && quoted.Contains('\''))
        end = rest[(quoted.Length + 1)..].IndexOf('\'') is >= 0 and var behind ? quoted.Length + behind : -1;

      return end < 0 ? throw new FormatException() : rest[..(end + 2)].ToString();
    }

    if (rest.StartsWith("$("))
      return ProjectText.Call(this._text, this._position) ?? throw new FormatException();

    var length = 0;
    while (length < rest.Length && (char.IsAsciiLetterOrDigit(rest[length]) || rest[length] is '_' or '.' or '-' or '+'))
      ++length;

    return length == 0 ? throw new FormatException()
      : length < rest.Length && rest[length] == '(' ? ProjectText.Call(this._text, this._position) ?? throw new FormatException()
      : rest[..length].ToString();
  }

  /// <summary>Equality as MSBuild has it: of numbers, else of truth values, else of texts without regard to case.</summary>
  private static bool AreEqual(string left, string right)
    => Number(left) is { } first && Number(right) is { } second ? first == second
      : Truth(left) is { } one && Truth(right) is { } other ? one == other
      : left.Equals(right, StringComparison.OrdinalIgnoreCase);

  private static double? Number(string text)
    => double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number
      : text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && int.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits) ? bits
      : null;

  /// <summary>The truth value a text stands for, or <see langword="null"/> where it stands for none.</summary>
  public static bool? Truth(string text) => text.ToUpperInvariant() switch {
    "TRUE" or "ON" or "YES" => true,
    "FALSE" or "OFF" or "NO" => false,
    _ => null
  };

}
