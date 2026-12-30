using System;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.PowerBasic.Parsing;

/// <summary>The kinds of the tokens of a PowerBASIC source.</summary>
internal enum PbTokenKind {

  /// <summary>A name or a keyword, with the type suffix it was written with; keywords are names the parser asks for by their spelling.</summary>
  Name,

  /// <summary>An equate, <c>%NAME</c>: its text with the <c>%</c>.</summary>
  Equate,

  /// <summary>An integer literal.</summary>
  Integer,

  /// <summary>A floating-point literal, or an integer one too large for 64 bits.</summary>
  Float,

  /// <summary>A string literal, its text without the quotes.</summary>
  String,

  /// <summary>An operator or a delimiter.</summary>
  Symbol,

  /// <summary>The items of a <c>DATA</c> statement, the raw text after the keyword.</summary>
  Data,

  /// <summary>A metastatement, <c>$NAME</c> at the start of a statement: its name in upper case, the rest of the line in <see cref="PbToken.Rest"/>.</summary>
  Meta,

  /// <summary>A line of inline assembler, <c>!</c> at the start of a statement: the instruction in <see cref="PbToken.Rest"/>.</summary>
  Asm,

  /// <summary>The end of a logical line.</summary>
  End,

  /// <summary>The end of the source, after the end of its last line.</summary>
  Eof

}

/// <summary>A token of a PowerBASIC source: its kind, its text, where it is and what a literal or a name carries.</summary>
internal sealed record PbToken : IToken<PbTokenKind> {

  /// <summary>A token without a value.</summary>
  public PbToken(PbTokenKind kind, string text, string file, int line, int column, int offset) {
    this.Kind = kind;
    this.Text = text;
    this.File = file;
    this.Line = line;
    this.Start = new(line, column, offset);
  }

  /// <inheritdoc />
  public PbTokenKind Kind { get; }

  /// <inheritdoc />
  public string Text { get; }

  /// <summary>The file the token is in: the source or a file it includes.</summary>
  public string File { get; }

  /// <summary>The 1-based line of the file the token is on.</summary>
  public int Line { get; }

  /// <summary>The value of an integer literal.</summary>
  public long Integer { get; init; }

  /// <summary>The value of a floating-point literal.</summary>
  public double Float { get; init; }

  /// <summary>The type suffix after a name or a number (<c>%</c>, <c>&amp;</c>, <c>&amp;&amp;</c>, <c>?</c>, <c>??</c>, <c>???</c>, <c>!</c>, <c>#</c>, <c>##</c>, <c>$</c>, <c>@</c>, <c>@@</c>), or empty.</summary>
  public string Suffix { get; init; } = "";

  /// <summary>Whether an integer literal was written in hexadecimal, octal or binary.</summary>
  public bool Radix { get; init; }

  /// <summary>The digits of a decimal literal as written, which decide whether a literal without a suffix is a <c>SINGLE</c>.</summary>
  public int Digits { get; init; }

  /// <summary>What follows a metastatement or an inline-assembler mark on its line.</summary>
  public string Rest { get; init; } = "";

  /// <summary>Whether the token starts its physical line, where a name followed by <c>:</c> is a label and a number is a line number.</summary>
  public bool LineStart { get; init; }

  /// <summary>Whether a <c>??</c> is glued to a value that follows it as a suffix, <c>a??15</c>, or to a bracket or a string before it, <c>f(x)??5</c>, which pb36 refuses as neither a suffix nor a coalescing.</summary>
  public bool GluedCoalesce { get; init; }

  /// <inheritdoc />
  public SourcePosition Start { get; }

  /// <inheritdoc />
  public SourcePosition End => this.Start with { Column = this.Start.Column + this.Text.Length, Offset = this.Start.Offset + this.Text.Length };

  /// <summary>Whether the token is a name without a suffix or a symbol spelled as the word, without regard to case.</summary>
  public bool Is(string word) => (this.Kind == PbTokenKind.Name && this.Suffix.Length == 0 || this.Kind == PbTokenKind.Symbol) && string.Equals(this.Text, word, StringComparison.OrdinalIgnoreCase);

  /// <summary>The token as a message names it.</summary>
  public string Describe() => this.Kind switch {
    PbTokenKind.End or PbTokenKind.Eof => "the end of the line",
    PbTokenKind.String => "\"" + this.Text + "\"",
    _ => this.Text + this.Suffix
  };

}

/// <summary>A syntax error of the source: where it is and what is wrong.</summary>
internal sealed class PbSyntaxException(string file, int line, string message) : Exception(message) {

  public string File { get; } = file;

  public int Line { get; } = line;

}
