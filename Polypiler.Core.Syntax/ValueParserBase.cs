using System;
using System.Collections.Generic;

namespace Polypiler.Core.Syntax;

/// <summary>
/// The runtime of a generated parser whose tokens are values: the buffer keeps them in its arrays, with
/// no object per token for backtracking to keep alive, and an expectation gives the token, or
/// <see langword="null"/> where another is next.
/// </summary>
/// <typeparam name="TToken">The token type of the language.</typeparam>
/// <typeparam name="TKind">The token kinds of the language.</typeparam>
/// <param name="source">The token source.</param>
public abstract class ValueParserBase<TToken, TKind>(ITokenSource<TToken> source) : ParserCore<TToken, TKind>(source) where TToken : struct, IToken<TKind> where TKind : struct, Enum {

  /// <summary>The token of a kind, consumed; <see langword="null"/> where another is next.</summary>
  /// <param name="kind">The kind.</param>
  protected TToken? Expect(TKind kind) {
    var token = this.ReadAt(this.Mark);
    if (!EqualityComparer<TKind>.Default.Equals(token.Kind, kind)) {
      this.Fail();
      return null;
    }

    this.Mark++;
    return token;
  }

  /// <summary>A keyword (<c>'if'</c> in the grammar), consumed.</summary>
  /// <param name="text">The keyword.</param>
  protected virtual TToken? ExpectKeyword(string text) => this.ExpectText(text);

  /// <summary>A soft keyword (<c>"match"</c> in the grammar), consumed.</summary>
  /// <param name="text">The soft keyword.</param>
  protected virtual TToken? ExpectSoftKeyword(string text) => this.ExpectText(text);

  /// <summary>An operator or delimiter (<c>'+'</c> in the grammar), consumed.</summary>
  /// <param name="text">The operator.</param>
  protected virtual TToken? ExpectOperator(string text) => this.ExpectText(text);

  /// <summary>The next token where its text is the one given, consumed.</summary>
  /// <param name="text">The text.</param>
  protected TToken? ExpectText(string text) {
    var token = this.ReadAt(this.Mark);
    if (!string.Equals(token.Text, text, StringComparison.Ordinal)) {
      this.Fail();
      return null;
    }

    this.Mark++;
    return token;
  }

  /// <summary>A token that must follow (<c>&amp;&amp;'x'</c>): its absence is an error at once.</summary>
  /// <param name="token">The result of expecting it.</param>
  /// <param name="expected">Its spelling, for the message.</param>
  protected TToken Forced(TToken? token, string expected) => token ?? throw this.ForcedTokenMissing(expected);

}
