using System;
using System.Collections.Generic;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Syntax.Lr;

/// <summary>
/// The token source of the LR test grammars: numbers, names, and every other character as itself. The
/// grammar half maps the kinds to its terminals; the positions count characters from 0.
/// </summary>
internal sealed class TestLexer(string text) {

  private int _at;

  /// <summary>The token kinds the lexer gives.</summary>
  public enum Kind { End, Number, Name, Char }

  /// <summary>A token: its kind, its text and where it starts.</summary>
  public sealed record Token(Kind Kind, string Text, int Offset) {

    /// <inheritdoc />
    public override string ToString() => this.Text;

  }

  /// <summary>The offset of the next character not yet read.</summary>
  public int Offset => this._at;

  /// <summary>The character at the offset after whitespace, without reading it; <c>'\0'</c> at the end.</summary>
  public char PeekChar() {
    this.SkipSpace();
    return this._at < text.Length ? text[this._at] : '\0';
  }

  /// <summary>Reads a run of characters up to a delimiter, the delimiter taken: what a regular expression literal is.</summary>
  public Token ReadUntil(char delimiter) {
    this.SkipSpace();
    var start = this._at;
    var end = text.IndexOf(delimiter, start + 1);
    this._at = end < 0 ? text.Length : end + 1;
    return new(Kind.Char, text[start..this._at], start);
  }

  /// <summary>The next token.</summary>
  public Token Next() {
    this.SkipSpace();
    var start = this._at;
    if (start == text.Length)
      return new(Kind.End, "", start);

    var c = text[start];
    if (char.IsAsciiDigit(c)) {
      while (this._at < text.Length && char.IsAsciiDigit(text[this._at]))
        this._at++;

      return new(Kind.Number, text[start..this._at], start);
    }

    if (char.IsAsciiLetter(c)) {
      while (this._at < text.Length && char.IsAsciiLetterOrDigit(text[this._at]))
        this._at++;

      return new(Kind.Name, text[start..this._at], start);
    }

    this._at++;
    return new(Kind.Char, c.ToString(), start);
  }

  private void SkipSpace() {
    while (this._at < text.Length && text[this._at] == ' ')
      this._at++;
  }

  /// <summary>The position of a token, as <see cref="LrParser"/> reports errors at.</summary>
  public static SourcePosition PositionOf(object? value) => value is Token token ? new(1, token.Offset + 1, token.Offset) : default;

  /// <summary>Maps a character token to the terminal a grammar gives it.</summary>
  /// <param name="token">The token.</param>
  /// <param name="terminals">The grammar's character terminals by character.</param>
  /// <param name="unknown">The terminal of a character the grammar does not know.</param>
  public static int Terminal(Token token, IReadOnlyDictionary<char, int> terminals, int unknown)
    => token.Kind == Kind.Char && terminals.TryGetValue(token.Text[0], out var terminal) ? terminal : unknown;

}
