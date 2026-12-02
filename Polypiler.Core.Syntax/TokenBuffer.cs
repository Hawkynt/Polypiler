using System;

namespace Polypiler.Core.Syntax;

/// <summary>
/// The tokens a parse has read so far, read from the source only when a rule asks for one past the
/// last (pegen's <c>_PyPegen_fill_token</c>): an error of the tokenizer surfaces where the parser
/// reaches it, and the tokens after a refused construct are never read.
/// </summary>
/// <typeparam name="TToken">The token type.</typeparam>
public sealed class TokenBuffer<TToken> where TToken : class {

  /// <summary>The capacity of the first token read: a parse over a short source never grows past it.</summary>
  private const int InitialLength = 16;

  /// <summary>
  /// The bits of an index within its chunk. The tokens are kept in chunks of 1024, each below the
  /// large-object threshold: a long source adds chunks and copies nothing, where one array doubling
  /// its way up copies every token again and puts its last copies on the large-object heap.
  /// </summary>
  private const int ChunkBits = 10;

  private const int ChunkLength = 1 << ChunkBits;

  private readonly ITokenSource<TToken> _source;
  private TToken[][] _chunks = [];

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

      return this._chunks[index >> ChunkBits][index & (ChunkLength - 1)];
    }
  }

  /// <summary>The last token read from the source; the first is read where none is yet.</summary>
  public TToken Last => this[Math.Max(this.Count - 1, 0)];

  private void Fill() {
    var token = this._source.Next();
    var chunk = this.Count >> ChunkBits;
    var at = this.Count & (ChunkLength - 1);
    if (chunk == this._chunks.Length) {
      // A new chunk: the first starts small and doubles up to the chunk length, the others are whole.
      Array.Resize(ref this._chunks, Math.Max(chunk * 2, 1));
      this._chunks[chunk] = new TToken[chunk == 0 ? InitialLength : ChunkLength];
    } else if (this._chunks[chunk] is null) {
      this._chunks[chunk] = new TToken[ChunkLength];
    } else if (at == this._chunks[chunk].Length) {
      Array.Resize(ref this._chunks[chunk], at * 2);
    }

    this._chunks[chunk][at] = token;
    this.Count++;
  }

}
