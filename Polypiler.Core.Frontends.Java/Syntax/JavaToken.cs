using System;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Java.Syntax;

/// <summary>The kinds of tokens of Java the lexer tells apart (JLS §3.5).</summary>
public enum JavaTokenKind {

  /// <summary>An identifier, the contextual keywords (<c>var</c>, <c>record</c>, <c>yield</c>, …) and <c>_</c> among them.</summary>
  Identifier,

  /// <summary>A reserved keyword, <c>true</c>, <c>false</c> and <c>null</c> among them.</summary>
  Keyword,

  /// <summary>An integer literal, <c>int</c> or <c>long</c>.</summary>
  Integer,

  /// <summary>A floating-point literal, <c>float</c> or <c>double</c>.</summary>
  Float,

  /// <summary>A character literal.</summary>
  Character,

  /// <summary>A string literal.</summary>
  String,

  /// <summary>A text block, <c>"""…"""</c>.</summary>
  TextBlock,

  /// <summary>A string or text block with an embedded expression, <c>\{…}</c>: a string template, which no release takes without preview.</summary>
  Template,

  /// <summary>An operator or a separator; a <c>&gt;</c> is always a token of its own, which a shift operator joins (JLS §3.12).</summary>
  Symbol,

  /// <summary>A lexical error, which ends the tokens; the parse reports it where it gets that far.</summary>
  Error,

  /// <summary>The end of the source.</summary>
  End

}

/// <summary>A place in a Java source: a line and a column from 1, a tab advancing the column to the next multiple of 8 plus 1, as javac counts.</summary>
/// <param name="Line">The line.</param>
/// <param name="Column">The column.</param>
public readonly record struct JavaPosition(int Line, int Column) {

  /// <inheritdoc/>
  public override string ToString() => $"{this.Line}:{this.Column}";

}

/// <summary>A token: its kind, its text as written, where it starts and ends, and whether it touches the token before it.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">The text as written, quotes and suffixes included; for an error, its message.</param>
/// <param name="At">Where it starts.</param>
/// <param name="EndAt">Where it ends: the place just after its last character.</param>
/// <param name="Glued">Whether nothing - no space, no comment - stands between the token before and this one.</param>
public sealed record JavaToken(JavaTokenKind Kind, string Text, JavaPosition At, JavaPosition EndAt, bool Glued) : IToken<JavaTokenKind> {

  /// <summary>The value of a literal: for a character, string or text block the characters it stands for.</summary>
  public string? Value { get; init; }

  /// <summary>For an error token, where javac reports it, which may lie inside the token.</summary>
  public JavaPosition ErrorAt { get; init; }

  /// <inheritdoc/>
  public SourcePosition Start => new(this.At.Line, this.At.Column, 0);

  /// <inheritdoc/>
  public SourcePosition End => new(this.EndAt.Line, this.EndAt.Column, 0);

}

/// <summary>A source the parser refuses: what is wrong, where, and whether it is invalid Java or Java outside the subset the grammar reads.</summary>
/// <param name="reason">What is wrong.</param>
/// <param name="at">Where.</param>
/// <param name="outsideSubset">Whether javac takes it and the grammar does not, rather than javac refusing it too.</param>
public sealed class JavaSyntaxException(string reason, JavaPosition at, bool outsideSubset = false) : Exception($"{at}: {reason}") {

  /// <summary>What is wrong, without the place.</summary>
  public string Reason { get; } = reason;

  /// <summary>Where.</summary>
  public JavaPosition At { get; } = at;

  /// <summary>Whether the source is valid Java with a construct outside the subset the grammar reads.</summary>
  public bool OutsideSubset { get; } = outsideSubset;

}
