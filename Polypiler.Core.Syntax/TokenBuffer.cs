using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Polypiler.Core.Syntax;

/// <summary>
/// The tokens a parse has read so far, read from the source only when a rule asks for one past the
/// last (pegen's <c>_PyPegen_fill_token</c>): an error of the tokenizer surfaces where the parser
/// reaches it, and the tokens after a refused construct are never read.
/// </summary>
/// <typeparam name="TToken">The token type.</typeparam>
public sealed class TokenBuffer<TToken> {

  /// <summary>The capacity of the first token read: a parse over a short source never grows past it.</summary>
  private const int InitialLength = 16;

  /// <summary>
  /// The bits of an index within its chunk. The tokens are kept in chunks of 1024, each below the
  /// large-object threshold: a long source adds chunks and copies nothing, where one array doubling
  /// its way up copies every token again and puts its last copies on the large-object heap.
  /// </summary>
  private const int ChunkBits = 10;

  private const int ChunkLength = 1 << ChunkBits;

  /// <summary>
  /// The most chunks a thread keeps for the next parse: those of a source of a quarter of a million
  /// tokens. A longer one allocates what it needs beyond them.
  /// </summary>
  internal const int PooledChunks = 256;

  /// <summary>
  /// The chunks released parses left on this thread. A parse holds every token it read until it
  /// ends - its rules may return to any of them - so the chunks of a long source outlive the young
  /// generation and are copied by the collector before they die; reused, they are made once.
  /// </summary>
  [ThreadStatic]
  private static Stack<TToken[]>? _pool;

  private readonly ITokenSource<TToken> _source;
  private TToken[][] _chunks = [];

  /// <summary>The first index still held: the chunks before it were released.</summary>
  private int _floor;

  /// <summary>Creates an empty buffer over a token source.</summary>
  /// <param name="source">The token source.</param>
  public TokenBuffer(ITokenSource<TToken> source) => this._source = source ?? throw new ArgumentNullException(nameof(source));

  /// <summary>The number of tokens read from the source.</summary>
  public int Count { get; private set; }

  /// <summary>The token at an index; the tokens up to it are read first where they are not yet.</summary>
  /// <param name="index">The index, 0 or more and not below what <see cref="Release"/> kept.</param>
  public TToken this[int index] {
    get {
      // One comparison: below the floor the index wraps past the count.
      if ((uint)(index - this._floor) >= (uint)(this.Count - this._floor))
        return this.Read(index);

      return this._chunks[index >> ChunkBits][index & (ChunkLength - 1)];
    }
  }

  /// <summary>The last token read from the source; the first is read where none is yet.</summary>
  public TToken Last => this[Math.Max(this.Count - 1, 0)];

  /// <summary>The chunks kept on this thread for the next parse.</summary>
  internal static int Pooled => _pool?.Count ?? 0;

  /// <summary>
  /// Ends the use of the tokens before an index, at the end of a parse: the chunks wholly before the
  /// one that holds it - or the last token, where that is earlier - are cleared and kept on this
  /// thread for the next buffer. What the parse's caller may still read, the position and the last
  /// token, stays, and reading on from the source goes on; a token read below it is an error.
  /// </summary>
  /// <param name="keepFrom">The first index still to be read.</param>
  public void Release(int keepFrom) {
    var floor = this._floor >> ChunkBits;
    var keep = Math.Min(keepFrom, this.Count - 1) >> ChunkBits;
    if (keep <= floor)
      return;

    // Every chunk before the one of the last token is whole and full.
    var pool = _pool ??= new();
    for (var chunk = floor; chunk < keep; chunk++) {
      if (RuntimeHelpers.IsReferenceOrContainsReferences<TToken>())
        Array.Clear(this._chunks[chunk]);

      if (pool.Count < PooledChunks)
        pool.Push(this._chunks[chunk]);

      this._chunks[chunk] = null!;
    }

    this._floor = keep << ChunkBits;
  }

  private TToken Read(int index) {
    if (index < this._floor)
      throw new InvalidOperationException($"Token {index} was released: the parse that read it has ended.");

    while (index >= this.Count)
      this.Fill();

    return this._chunks[index >> ChunkBits][index & (ChunkLength - 1)];
  }

  private void Fill() {
    var token = this._source.Next();
    var chunk = this.Count >> ChunkBits;
    var at = this.Count & (ChunkLength - 1);
    if (chunk == this._chunks.Length) {
      // A new chunk: one a parse before left, else the first starts small and doubles up to the
      // chunk length and the others are whole.
      Array.Resize(ref this._chunks, Math.Max(chunk * 2, 1));
      this._chunks[chunk] = Rent() ?? new TToken[chunk == 0 ? InitialLength : ChunkLength];
    } else if (this._chunks[chunk] is null) {
      this._chunks[chunk] = Rent() ?? new TToken[ChunkLength];
    } else if (at == this._chunks[chunk].Length) {
      Array.Resize(ref this._chunks[chunk], at * 2);
    }

    this._chunks[chunk][at] = token;
    this.Count++;
  }

  private static TToken[]? Rent() => _pool is { Count: > 0 } pool ? pool.Pop() : null;

}
