using System;

namespace Polypiler.Core.Syntax;

/// <summary>
/// The tokens a parse has read so far, read from the source only when a rule asks for one past the
/// last (pegen's <c>_PyPegen_fill_token</c>): an error of the tokenizer surfaces where the parser
/// reaches it, and the tokens after a refused construct are never read.
/// </summary>
/// <typeparam name="TToken">The token type.</typeparam>
public sealed class TokenBuffer<TToken> where TToken : class {

  /// <summary>The capacity of the first token read: a parse over a short source never grows past it, and a long one doubles its way up as it fills.</summary>
  private const int InitialLength = 16;

  private readonly ITokenSource<TToken> _source;
  private TToken[]? _tokens;

  /// <summary>Creates an empty buffer over a token source.</summary>
  /// <param name="source">The token source.</param>
  public TokenBuffer(ITokenSource<TToken> source) => this._source = source ?? throw new ArgumentNullException(nameof(source));

  /// <summary>The number of tokens read from the source.</summary>
  public int Count { get; private set; }

  /// <summary>The token at an index; the tokens up to it are read first where they are not yet.</summary>
  /// <param name="index">The index, 0 or more.</param>
  public TToken this[int index] {
    get {
      while (index >= this.Count)
        this.Fill();

      return this._tokens![index];
    }
  }

  /// <summary>The last token read from the source; the first is read where none is yet.</summary>
  public TToken Last => this.Count == 0 ? this[0] : this._tokens![this.Count - 1];

  /// <summary>
  /// Releases the entries at and beyond an index, so that a source which can seek re-reads them: the
  /// modeful read of #1647 truncates to a rewind and refills from the raw position the source is set to.
  /// A count at or above <see cref="Count"/> is a no-op.
  /// </summary>
  /// <param name="count">The number of entries to keep.</param>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
  public void Truncate(int count) {
    ArgumentOutOfRangeException.ThrowIfNegative(count);
    if (count < this.Count)
      this.Count = count;
  }

  private void Fill() {
    var token = this._source.Next();
    var tokens = this._tokens ??= new TToken[InitialLength];
    if (this.Count == tokens.Length)
      Array.Resize(ref this._tokens, tokens.Length * 2);

    this._tokens![this.Count++] = token;
  }

}
