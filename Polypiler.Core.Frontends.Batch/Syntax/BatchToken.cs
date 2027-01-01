using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Batch.Syntax;

/// <summary>The token kinds of one Batch command, as <see cref="BatchStageLexer"/> reads them.</summary>
public enum BatchTokenKind {

  /// <summary>The end of the command.</summary>
  End,

  /// <summary>One run of spaces and tabs: every <c>[ \t]+</c> the command forms anchor on.</summary>
  Space,

  /// <summary>A name: <c>[A-Za-z_][A-Za-z_0-9]*</c>. The keywords are names matched by text.</summary>
  Name,

  /// <summary>Any other run: a word no form anchors on, which no rule reads as a name or an operand.</summary>
  Word,

  /// <summary>A canonical decimal Int32-shaped literal: <c>0</c> or <c>-?[1-9][0-9]*</c>, of any width.</summary>
  Number,

  /// <summary>A percent expansion of an environment variable: <c>%NAME%</c>.</summary>
  Percent,

  /// <summary>A delayed expansion of an environment variable: <c>!NAME!</c>.</summary>
  Delayed,

  /// <summary>A positional parameter: <c>%1</c> to <c>%9</c>.</summary>
  Positional,

  /// <summary>A FOR iterator: <c>%%X</c>.</summary>
  Iter,

  /// <summary>A label with its colon: <c>:name</c>, <c>:eof</c>.</summary>
  Label,

  /// <summary>The parentheses, commas and stray quote of a command: punctuation no rule anchors an operand on.</summary>
  Punctuation,

  /// <summary>An <c>=</c>, its own token wherever it stands.</summary>
  Equal,

  /// <summary>The raw run of a FOR bound: everything up to the next comma or closing parenthesis.</summary>
  Bound,

  /// <summary>A raw run kept whole: the expression of a quoted SET /A, the tail of a compound FOR.</summary>
  Raw,

}

/// <summary>A token of one Batch command stage.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">The text.</param>
/// <param name="Start">Where the token starts.</param>
/// <param name="End">Where the token ends.</param>
internal sealed record BatchToken(BatchTokenKind Kind, string Text, SourcePosition Start, SourcePosition End) : IToken<BatchTokenKind>;
