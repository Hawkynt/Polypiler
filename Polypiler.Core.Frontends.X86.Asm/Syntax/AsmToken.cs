using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.X86.Asm.Syntax;

/// <summary>The token kinds of x86 assembler text, as <see cref="AsmLexer"/> reads them.</summary>
public enum AsmTokenKind {

  /// <summary>The end of the input.</summary>
  End,

  /// <summary>The end of a logical line: a line break not escaped by a backslash.</summary>
  Eol,

  /// <summary>A name: a register, a mnemonic, a keyword or a symbol, told apart by the parser.</summary>
  Name,

  /// <summary>A numeric constant in one of NASM's spellings; its value is read by the parser.</summary>
  Number,

  /// <summary>A quoted string or character constant, the quotes included.</summary>
  String,

  /// <summary>An operator or a punctuation mark.</summary>
  Operator,

  /// <summary>A preprocessor directive at the start of a line: <c>%define</c>, <c>%rep</c>.</summary>
  Preprocessor,

  /// <summary>A character no token starts with, or an unterminated string: the text is the message.</summary>
  Error,

  /// <summary>The line number column of a listing line.</summary>
  LineNumber,

  /// <summary>The address column of a listing line.</summary>
  Address,

  /// <summary>The machine-bytes column of a listing line, its continuation lines joined.</summary>
  Bytes,

}

/// <summary>A token of x86 assembler text.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">The text.</param>
/// <param name="Start">Where the token starts.</param>
/// <param name="End">Where the token ends.</param>
/// <param name="LogicalLine">The first physical line of the logical line the token stands on: the line NASM reports an error of it at.</param>
public sealed record AsmToken(AsmTokenKind Kind, string Text, SourcePosition Start, SourcePosition End, int LogicalLine) : IToken<AsmTokenKind> {

  /// <summary>The text in lower case, which mnemonics, registers and keywords are matched by: made once, by the lexer.</summary>
  public string Word { get; } = Kind == AsmTokenKind.Name ? Text.ToLowerInvariant() : Text;

}
