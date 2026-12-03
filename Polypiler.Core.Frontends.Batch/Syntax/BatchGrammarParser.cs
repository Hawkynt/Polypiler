using System;
using System.Collections.Generic;
using Polypiler.Core;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Batch.Syntax;

/// <summary>
/// The parser <c>batch.pgram</c> generates (#1644) - the hand-written half over the stage lexer. Each
/// entry reads one unit the phase splits out: a chain stage, a line of the flow walk, a FOR header -
/// and anchors it at the end, the way the hand-written regular expressions anchored their forms. What
/// a form does not read answers <see langword="null"/>: the phase turns that into the refusal with the
/// command text, as it did with the failed match; the CALL argument rules ride a refusal of their own
/// out of the stage action, past the ordered choice, untouched. Keywords match names by text
/// case-insensitively, as cmd reads them; what the forms captured raw - a SET /A expression, a CALL
/// argument - the actions take as written from the token span.
/// </summary>
internal sealed partial class BatchGrammarParser {

  private readonly string _text;
  private readonly int _line;
  private readonly string _separator;

  private BatchGrammarParser(string text, int line = 1, string separator = "")
    : base(new TokenList(BatchStageLexer.Lex(text, line))) {
    this._text = text;
    this._line = line;
    this._separator = separator;
  }

  /// <summary>The leading words of the command forms, the order <see cref="Stage"/> tries them in.</summary>
  private static readonly string[] _stageWords = ["call", "endlocal", "exit", "goto", "set"];

  /// <summary>Reads a preamble line; <see langword="null"/> where the line is not one.</summary>
  /// <param name="text">The line.</param>
  /// <returns>The mode the preamble names, or <see langword="null"/>.</returns>
  public static PreambleResult? TryPreamble(string text) => Try(text, "setlocal", static parser => parser.ParsePreamble());

  /// <summary>Reads a label line; <see langword="null"/> where the line is not one.</summary>
  /// <param name="text">The line.</param>
  /// <returns>The name, without its colon, or <see langword="null"/>.</returns>
  public static string? TryLabel(string text) => Try(text, ":", static parser => parser.ParseLabel());

  /// <summary>Reads an <c>IF ... GOTO</c> line; <see langword="null"/> where the line is not one.</summary>
  /// <param name="text">The line.</param>
  /// <returns>The operands, comparison and target, or <see langword="null"/>.</returns>
  public static IfGotoResult? TryIfGoto(string text) => Try(text, "if", static parser => parser.ParseIfGoto());

  /// <summary>Reads an <c>IF ... (set "D=V1") else (set "D=V2")</c> line; <see langword="null"/> where the line is not one.</summary>
  /// <param name="text">The line.</param>
  /// <returns>The comparison, destination and branch values, or <see langword="null"/>.</returns>
  public static IfAssignResult? TryIfAssign(string text) => Try(text, "if", static parser => parser.ParseIfAssign());

  /// <summary>Reads a guarded trap-exit <c>IF</c> line; <see langword="null"/> where the line is not one.</summary>
  /// <param name="text">The line.</param>
  /// <returns>The condition operands and exit status, or <see langword="null"/>.</returns>
  public static IfTrapExitResult? TryIfTrapExit(string text) => Try(text, "if", static parser => parser.ParseIfTrapExit());

  /// <summary>Reads a single-line numeric <c>FOR /L</c>; <see langword="null"/> where the line is not one.</summary>
  /// <param name="text">The line.</param>
  /// <returns>The bounds and body, or <see langword="null"/>.</returns>
  public static ForNumericResult? TryForNumeric(string text) => Try(text, "for", static parser => parser.ParseForNumeric());

  /// <summary>Reads the opening line of a compound <c>FOR /L</c>; <see langword="null"/> where it is not one.</summary>
  /// <param name="text">The line.</param>
  /// <returns>The bounds and the tail of the body, or <see langword="null"/>.</returns>
  public static ForHeaderResult? TryForHeader(string text) => Try(text, "for", static parser => parser.ParseForHeader());

  /// <summary>Reads a <c>GOTO</c> command; <see langword="null"/> where the command is not one.</summary>
  /// <param name="text">The command.</param>
  /// <returns>The target, or <see langword="null"/>.</returns>
  public static GotoStage? TryGoto(string text) => Try(text, "goto", static parser => parser.ParseGoto());

  /// <summary>Reads an <c>EXIT /B</c> command; <see langword="null"/> where the command is not one.</summary>
  /// <param name="text">The command.</param>
  /// <returns>The status operand, or <see langword="null"/>.</returns>
  public static ExitStage? TryExit(string text) => Try(text, "exit", static parser => parser.ParseExit());

  /// <summary>Reads a <c>SET /A</c> command; <see langword="null"/> where the command is not one.</summary>
  /// <param name="text">The command.</param>
  /// <returns>The destination and expression, or <see langword="null"/>.</returns>
  public static SetArithStage? TrySetArith(string text) => Try(text, "set", static parser => parser.ParseSetArith());

  /// <summary>Reads one command of a chain; <see langword="null"/> where no form reads it.</summary>
  /// <param name="text">The command.</param>
  /// <param name="line">The source line, for the token positions.</param>
  /// <param name="separator">The chain separator the command carries into the line.</param>
  /// <returns>The stage, or <see langword="null"/>.</returns>
  public static ParsedStage? TryStage(string text, int line, string separator) {
    if (!StartsAsAny(text))
      return null;

    try {
      return new BatchGrammarParser(text, line, separator).ParseStage();
    } catch (SyntaxErrorException) {
      return null;
    }
  }

  /// <summary>
  /// Reads with the rule of one form, whose first word the entry names. Every form anchors its first
  /// token at position zero, so text that does not start with that word is no command of the form -
  /// the same answer the failed match gave, without lexing a command that cannot stand.
  /// </summary>
  private static TResult? Try<TResult>(string text, string first, Func<BatchGrammarParser, TResult?> parse)
    where TResult : class {
    if (!text.StartsWith(first, StringComparison.OrdinalIgnoreCase))
      return null;

    try {
      return parse(new BatchGrammarParser(text));
    } catch (SyntaxErrorException) {
      return null;
    }
  }

  /// <summary>Whether the command begins with a word some command form starts on.</summary>
  private static bool StartsAsAny(string text) {
    foreach (var word in _stageWords)
      if (text.StartsWith(word, StringComparison.OrdinalIgnoreCase))
        return true;

    return false;
  }

  /// <summary>A keyword as a name, case-insensitively: cmd reads <c>SET</c> and <c>set</c> alike.</summary>
  /// <param name="text">The keyword.</param>
  protected override BatchToken? ExpectKeyword(string text) {
    var token = this.Peek();
    if (token.Kind != BatchTokenKind.Name || !string.Equals(token.Text, text, StringComparison.OrdinalIgnoreCase)) {
      this.Fail();
      return null;
    }

    this.Mark++;
    return token;
  }

  /// <summary>An operator by text, case-insensitively: <c>/A</c> is <c>/a</c> to cmd.</summary>
  /// <param name="text">The operator.</param>
  protected override BatchToken? ExpectOperator(string text) {
    var token = this.Peek();
    if (!string.Equals(token.Text, text, StringComparison.OrdinalIgnoreCase)) {
      this.Fail();
      return null;
    }

    this.Mark++;
    return token;
  }

  /// <summary>Any token but the end: what a CALL holds between its label and the end of the command.</summary>
  private BatchToken? NotEnd() {
    var token = this.Peek();
    if (token.Kind == BatchTokenKind.End) {
      this.Fail();
      return null;
    }

    this.Mark++;
    return token;
  }

  /// <summary>
  /// The text a run of tokens stands for, exactly as the command holds it: the CALL arguments, raw.
  /// The whitespace runs around them are not part of them - the hand-written form's greedy <c>[ \t]+</c>
  /// consumed the leading run and its <c>$.+</c> could not end on one, so the group was the middle.
  /// </summary>
  private string Span(IReadOnlyList<BatchToken> tokens) {
    var first = 0;
    var last = tokens.Count - 1;
    while (first <= last && tokens[first].Kind == BatchTokenKind.Space)
      ++first;

    while (last >= first && tokens[last].Kind == BatchTokenKind.Space)
      --last;

    return first > last ? string.Empty : this._text[tokens[first].Start.Offset..tokens[last].End.Offset];
  }

  /// <summary>Whether the mode word of a SETLOCAL enables delayed expansion.</summary>
  private bool EnablesDelayed(BatchToken mode) =>
    mode.Text.Equals("EnableDelayedExpansion", StringComparison.OrdinalIgnoreCase);

  /// <summary>
  /// A labelled jump target with a leading colon: <c>:eof</c> stays as written, and any other
  /// <c>:label</c> yields the label name without its colon.
  /// </summary>
  private string LabelTarget(BatchToken target)
    => target.Text.Equals(":eof", StringComparison.OrdinalIgnoreCase) ? target.Text : target.Text[1..];

  /// <summary>Builds a conditional assignment when both branches target the same variable.</summary>
  private IfAssignResult? BuildIfAssign(string left, string comparison, string right, string dest1, string val1, string dest2, string val2)
    => dest1.Equals(dest2, StringComparison.OrdinalIgnoreCase) ? new(left, comparison, right, dest1, val1, val2) : null;

  /// <summary>
  /// The positional values of a CALL, bound from the raw arguments as the hand-written form's stage
  /// builder did them, in its order before any command of the line ran: a refusal of the frontend
  /// rides the parse of the stage out untouched, exactly where the builder threw it.
  /// </summary>
  private int[] CallValues(IReadOnlyList<BatchToken> arguments) {
    var rawArgs = this.Span(arguments).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
    if (rawArgs.Length > 9)
      throw new BatchFrontend.Refusal(this._line, "CALL with more than nine positional arguments");
    var values = new int[rawArgs.Length];
    for (var index = 0; index < rawArgs.Length; ++index) {
      if (rawArgs[index].Contains('%', StringComparison.Ordinal))
        throw new BatchFrontend.Refusal(this._line, $"dynamic CALL argument {rawArgs[index]}");
      values[index] = (int)BatchFrontend.Constant(rawArgs[index], this._line).Value;
    }

    return values;
  }

  /// <summary>The tokens of one command, the end token again after them, as every token source gives it.</summary>
  private sealed class TokenList(IReadOnlyList<BatchToken> tokens) : ITokenSource<BatchToken> {

    private int _next;

    public BatchToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

  }

}
