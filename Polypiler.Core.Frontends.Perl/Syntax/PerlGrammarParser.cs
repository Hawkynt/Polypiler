using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The parser <c>perl.pgram</c> generates (#1616) — the hand-written half over the hand lexer. The seed
/// reads terms in one mode through the token buffer; the operator mode, the mode switch in the hooks
/// and the mark translation between the two tokenizations arrive with the expression grammar on the
/// mode-keyed runtime (#1647). Nothing runs this until the frontend switches, and the hand parser
/// (<see cref="PerlParser"/>) stays in production until the trees and the oracle agree.
/// </summary>
internal sealed partial class PerlGrammarParser {

  /// <summary>The lexer's host for the seed: the pragmas that change lexing join with their rules.</summary>
  private sealed class SeedHost : IPerlLexerHost {

    public bool ApostropheSeparates => false;

    public bool Utf8 => false;

  }

  /// <summary>The token source of the buffer: the term-mode reading, one token at a time.</summary>
  private sealed class TermSource(PerlLexer lexer) : ITokenSource<PerlToken> {

    public PerlToken Next() => lexer.Next(term: true);

  }

  private readonly PerlUnit _unit = new("main", null);

  /// <summary>Prepares a parse of a file.</summary>
  public PerlGrammarParser(string source)
    : this(new PerlLexer(new PerlText(source, 1), 0, source.Length, new SeedHost(), nested: false)) {
  }

  private PerlGrammarParser(PerlLexer lexer) : base(new TermSource(lexer)) {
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
