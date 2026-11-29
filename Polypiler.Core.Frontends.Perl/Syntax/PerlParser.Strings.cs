using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The hand parser as a quote host: the conversion of quoted tokens itself stands in <see cref="PerlStrings"/>,
/// shared with the grammar half; what is bound to this parser — its scope, its variables, its errors and its
/// re-parse of embedded code — is stated here.
/// </summary>
internal sealed partial class PerlParser : IQuoteHost {

  bool IQuoteHost.Utf8 => this._scope.Utf8;

  bool IQuoteHost.Feature(string name) => this.Feature(name);

  int IQuoteHost.Line => this._lexer.Line;

  PerlVariable IQuoteHost.Variable(char sigil, string name, int line) => this.Variable(sigil, name, line);

  PerlSyntaxException IQuoteHost.Error(string message, int line) => this.Error(message, line);

  PerlExpr IQuoteHost.ParseEmbedded(PerlText text, int start, int end, bool block) => this.ParseEmbedded(text, start, end, block);

  /// <summary>Parses the code at <c>[start, end)</c> of a text: an expression, or with <paramref name="block"/> statements whose last value counts.</summary>
  private PerlExpr ParseEmbedded(PerlText text, int start, int end, bool block) {
    var saved = this._lexer;
    this._lexer = new PerlLexer(text, start, end, this, nested: true);
    try {
      var line = this._lexer.Line;
      if (block) {
        var statements = this.InScope(() => this.ParseStatements(closing: false));
        return new PerlDoBlock(new PerlBlock(statements) { Line = line }) { Line = line };
      }
      var expression = this.ParseExpression();
      var token = this.PeekOperator();
      if (token.Kind != PerlTokenKind.End)
        throw this.Unexpected(token, "the end of the interpolated expression");
      return expression;
    } finally {
      this._lexer = saved;
    }
  }

}
