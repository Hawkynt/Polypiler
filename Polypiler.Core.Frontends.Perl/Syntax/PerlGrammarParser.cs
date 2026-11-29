using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The parser <c>perl.pgram</c> generates (#1616) — the hand-written half over the hand lexer, on the
/// mode-keyed runtime of #1647. The lexer decides <c>/</c> as division or pattern, here-documents,
/// quote-words and file tests from the parser's expectation, so the same position has two tokenizations
/// with different index spaces: two journals, one per mode, each lexed lazily from its own lexer over
/// the same text. <see cref="ParserBase{Token,Kind}.ReadAt"/> serves the active journal, the hooks
/// <c>term</c> and <c>operator</c> switch the mode, and <see cref="ParserBase{Token,Kind}.Mark"/>
/// translates a mark between the journals by raw position, so a rewind across a mode change lands on
/// the same raw position. <see cref="ParserBase{Token,Kind}.MemoState"/> carries the mode in its low
/// bit and the pragma generation above it, so no rule result crosses a mode or a pragma boundary.
/// Nothing runs this until the frontend switches; <see cref="PerlParser"/> stays in production until
/// the trees and the oracle agree.
/// </summary>
internal sealed partial class PerlGrammarParser {

  /// <summary>The mode of the term reading; the lexer's <c>term: true</c>.</summary>
  private const int TermMode = 0;

  /// <summary>The mode of the operator reading; the lexer's <c>term: false</c>.</summary>
  private const int OperatorMode = 1;

  /// <summary>The lexer's host: the pragmas that change lexing report through it as their rules arrive.</summary>
  private sealed class GrammarHost : IPerlLexerHost {

    public bool ApostropheSeparates => false;

    public bool Utf8 => false;

  }

  private static readonly GrammarHost _host = new();

  private readonly PerlLexer _termLexer;
  private readonly PerlLexer _operatorLexer;
  private readonly List<PerlToken> _termJournal = [];
  private readonly List<PerlToken> _operatorJournal = [];
  private readonly Stack<int> _savedState = new();
  private readonly PerlUnit _unit = new("main", null);
  private int _pragmaGeneration;
  private int _markMode = TermMode;

  /// <summary>Prepares a parse of a file.</summary>
  public PerlGrammarParser(string source)
    : this(new PerlLexer(new PerlText(source, 1), 0, source.Length, _host, nested: false), source) {
  }

  private PerlGrammarParser(PerlLexer termLexer, string source) : base(new NeverSource()) {
    this._termLexer = termLexer;
    this._operatorLexer = new PerlLexer(new PerlText(source, 1), 0, source.Length, _host, nested: false);
  }

  /// <summary>
  /// The buffer is never read: every token comes from a journal through <see cref="ReadAt"/>, and the
  /// error paths raise Perl's own exceptions below, so the runtime source is never asked for a token.
  /// </summary>
  private sealed class NeverSource : ITokenSource<PerlToken> {

    public PerlToken Next() => throw new InvalidOperationException("the Perl parser reads its journals, not the buffer");

  }

  /// <summary>The journal of the active mode, filled to the index.</summary>
  protected override PerlToken ReadAt(int index) {
    var journal = this.Mode == OperatorMode ? this._operatorJournal : this._termJournal;
    var lexer = this.Mode == OperatorMode ? this._operatorLexer : this._termLexer;
    while (index >= journal.Count)
      journal.Add(lexer.Next(term: this.Mode == TermMode));

    return journal[index];
  }

  /// <summary>The position, translated between the journals when the active mode differs from the stored one.</summary>
  protected override int Mark {
    get {
      if (this._markMode != this.Mode)
        (base.Mark, this._markMode) = (this.Translate(base.Mark, this._markMode), this.Mode);

      return base.Mark;
    }
    set {
      if (this._markMode != this.Mode)
        (base.Mark, this._markMode) = (this.Translate(value, this._markMode), this.Mode);
      else
        base.Mark = value;
    }
  }

  /// <summary>The index in the active mode of the raw position of a mark expressed in another: the last token starting at or before it.</summary>
  private int Translate(int mark, int from) {
    var source = from == OperatorMode ? this._operatorJournal : this._termJournal;
    var raw = mark < source.Count ? source[mark].Start : source.Count > 0 ? source[^1].End : 0;
    var target = this.Mode == OperatorMode ? this._operatorJournal : this._termJournal;
    var index = 0;
    for (var i = 0; i < target.Count && target[i].Start <= raw; i++)
      index = i;

    return index;
  }

  /// <summary>Reads the wrapped span in term mode; the memo state follows the mode and the pragma generation.</summary>
  private void EnterTerm() {
    this._savedState.Push(this.MemoState);
    this.Mode = TermMode;
    this.MemoState = (this._pragmaGeneration << 1) | TermMode;
  }

  /// <inheritdoc cref="EnterTerm"/>
  private void LeaveTerm() {
    this.MemoState = this._savedState.Pop();
    this.Mode = this.MemoState & 1;
  }

  /// <summary>Reads the wrapped span in operator mode, where <c>/</c> is division and a quote-word is not read.</summary>
  private void EnterOperator() {
    this._savedState.Push(this.MemoState);
    this.Mode = OperatorMode;
    this.MemoState = (this._pragmaGeneration << 1) | OperatorMode;
  }

  /// <inheritdoc cref="EnterOperator"/>
  private void LeaveOperator() {
    this.MemoState = this._savedState.Pop();
    this.Mode = this.MemoState & 1;
  }

  /// <summary>
  /// The error of a missing forced group, at the next token of the active mode. The base reads the
  /// last token from the buffer; this parser has no buffer, so the same error goes on the next journal
  /// token instead (<c>RAISE_SYNTAX_ERROR_ON_NEXT_TOKEN</c>).
  /// </summary>
  protected override Exception ForcedResultMissing(string expected) => this.RaiseSyntaxErrorOnNextToken($"expected ({expected})");

  /// <summary>
  /// Invalidates the memoized rules the pragmas change, bumping the generation above the mode bit.
  /// The <c>use</c> rules call it for <c>utf8</c> and the apostrophe feature, whose effect the lexer
  /// reads live from the host but the memo tables may not.
  /// </summary>
  private void InvalidateMemo() {
    this._pragmaGeneration++;
    this.MemoState = (this._pragmaGeneration << 1) | this.Mode;
  }

  private PerlToken? ReadEnd() => this.Peek().Kind == PerlTokenKind.End ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadScalarTerm() => this.Peek() is { Kind: PerlTokenKind.Variable, Sigil: '$' } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadWordTerm() => this.Peek() is { Kind: PerlTokenKind.Word, AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadSemicolonTerm() => this.Peek().Is(";") ? this.TokenAt(this.Mark++) : null;

  private PerlDocument MakeDocument(List<PerlStatement> statements) => new(statements, this._unit) { Line = 1 };

  private PerlStatement ExpressionStatement(PerlToken scalar)
    => new PerlExpressionStatement(new PerlVariable('$', scalar.Text, null) { Line = scalar.Line }) { Line = scalar.Line };

  private PerlStatement WordStatement(PerlToken word)
    => new PerlExpressionStatement(new PerlCall(word.Text, []) { Line = word.Line }) { Line = word.Line };

  private PerlStatement EmptyStatement() => new PerlEmpty { Line = this.Peek().Line };

}
