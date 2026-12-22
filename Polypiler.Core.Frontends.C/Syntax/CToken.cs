using System;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.C.Syntax;

/// <summary>The kinds of tokens of C the lexer tells apart (ISO/IEC 9899:2018 §6.4).</summary>
public enum CTokenKind {

  /// <summary>An identifier.</summary>
  Identifier,

  /// <summary>A keyword (§6.4.1), and the keyword a macro of a standard header stands for, <c>bool</c> after <c>&lt;stdbool.h&gt;</c> among them.</summary>
  Keyword,

  /// <summary>An integer constant.</summary>
  Integer,

  /// <summary>A floating constant.</summary>
  Float,

  /// <summary>A character constant, with its encoding prefix.</summary>
  Character,

  /// <summary>A string literal, with its encoding prefix.</summary>
  String,

  /// <summary>A punctuator; a digraph is held as the punctuator it spells (§6.4.6).</summary>
  Symbol,

  /// <summary>A character no token starts with, or a quote that no closing quote ends: what clang lexes as an unknown token, which no rule reads.</summary>
  Unknown,

  /// <summary>The end of the source.</summary>
  End

}

/// <summary>A place in a C source as clang counts it: a line from 1, and a column from 1 that counts the bytes of the line's UTF-8, a tab one.</summary>
/// <param name="Line">The line.</param>
/// <param name="Column">The column.</param>
public readonly record struct CPosition(int Line, int Column) : IComparable<CPosition> {

  /// <inheritdoc/>
  public int CompareTo(CPosition other) => this.Line != other.Line ? this.Line.CompareTo(other.Line) : this.Column.CompareTo(other.Column);

  /// <summary>Whether a place comes before another.</summary>
  public static bool operator <(CPosition left, CPosition right) => left.CompareTo(right) < 0;

  /// <summary>Whether a place comes after another.</summary>
  public static bool operator >(CPosition left, CPosition right) => left.CompareTo(right) > 0;

  /// <summary>Whether a place comes before another or is it.</summary>
  public static bool operator <=(CPosition left, CPosition right) => left.CompareTo(right) <= 0;

  /// <summary>Whether a place comes after another or is it.</summary>
  public static bool operator >=(CPosition left, CPosition right) => left.CompareTo(right) >= 0;

  /// <inheritdoc/>
  public override string ToString() => $"{this.Line}:{this.Column}";

}

/// <summary>A token: its kind, its text, and where it starts and ends.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">The text: as written for a constant or literal, prefix and suffix included; the punctuator a digraph spells; the keyword a header's macro stands for.</param>
/// <param name="At">Where it starts.</param>
/// <param name="EndAt">Where it ends: the place just after its last character, as clang's end of a token.</param>
public sealed record CToken(CTokenKind Kind, string Text, CPosition At, CPosition EndAt) : IToken<CTokenKind> {

  /// <summary>For a keyword a header's macro stands for, the macro's name as written; otherwise the text.</summary>
  public string Spelling { get; init; } = Text;

  /// <inheritdoc/>
  public SourcePosition Start => new(this.At.Line, this.At.Column, 0);

  /// <inheritdoc/>
  public SourcePosition End => new(this.EndAt.Line, this.EndAt.Column, 0);

}

/// <summary>A source the frontend refuses: what is wrong, where, and whether clang refuses it too or it is C outside the subset the grammar reads.</summary>
/// <param name="reason">What is wrong.</param>
/// <param name="at">Where.</param>
/// <param name="outsideSubset">Whether the construct is named as outside the subset - a C23 spelling, an extension, a directive - rather than invalid C17.</param>
public sealed class CSyntaxException(string reason, CPosition at, bool outsideSubset = false) : Exception($"{at}: {reason}") {

  /// <summary>What is wrong, without the place.</summary>
  public string Reason { get; } = reason;

  /// <summary>Where.</summary>
  public CPosition At { get; } = at;

  /// <summary>Whether the source holds a construct outside the subset, named by <see cref="Reason"/>.</summary>
  public bool OutsideSubset { get; } = outsideSubset;

}
