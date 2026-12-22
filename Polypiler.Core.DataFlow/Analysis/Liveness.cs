using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Polypiler.Core.DataFlow.Analysis;

/// <summary>
/// The values live into and out of each block of a DIR function (#2211): a value is live at a point when
/// some path from it reads the value before the end of the function. Parameters and instruction results
/// are tracked; constants are usable everywhere and are not. A block's parameters are defined on entry to
/// it, so one read in the block or after it is live into the block and not out of the predecessors, which
/// pass it as an edge argument instead. Computed backwards to a fixed point over the blocks the entry
/// reaches; a block it does not reach has nothing live.
/// </summary>
public sealed class Liveness {

  private readonly ulong[][] _in;
  private readonly ulong[][] _out;
  private readonly int _values;

  private Liveness(DirFunction function) {
    var graph = new DirGraph(function);
    this._values = function.ValueCount;
    var words = (this._values + 63) / 64;
    this._in = new ulong[graph.Count][];
    this._out = new ulong[graph.Count][];
    var gen = new ulong[graph.Count][];
    var kill = new ulong[graph.Count][];
    var parameters = new ulong[graph.Count][];
    for (var block = 0; block < graph.Count; ++block) {
      (this._in[block], this._out[block], gen[block], kill[block], parameters[block]) = (new ulong[words], new ulong[words], new ulong[words], new ulong[words], new ulong[words]);
      var handle = new DirBlock(block);
      foreach (var parameter in function.ParametersOf(handle))
        Set(parameters[block], parameter);
      foreach (var value in function.InstructionsOf(handle))
        Set(kill[block], value);
      if (!graph.Reachable[block])
        continue;

      var uses = function.InstructionsOf(handle).SelectMany(value => function.InstructionOf(value).Arguments);
      if (function.TerminatorOf(handle) is { } terminator)
        uses = uses.Concat(terminator.Operands).Concat(terminator.Edges.SelectMany(edge => edge.Arguments));
      foreach (var use in uses)
        if (function.KindOf(use) != DirValueKind.Constant && !Has(kill[block], use))
          Set(gen[block], use);
    }

    for (var changed = true; changed;) {
      changed = false;
      foreach (var block in graph.ReversePostorder.Reverse()) {
        var live = this._out[block];
        foreach (var successor in graph.Successors[block])
          for (var word = 0; word < words; ++word)
            live[word] |= this._in[successor][word] & ~parameters[successor][word];

        var into = this._in[block];
        for (var word = 0; word < words; ++word) {
          var next = gen[block][word] | (live[word] & ~kill[block][word]);
          changed |= next != into[word];
          into[word] = next;
        }
      }
    }
  }

  /// <summary>Computes the liveness of a function.</summary>
  /// <param name="function">The function.</param>
  /// <returns>The live values of every block.</returns>
  public static Liveness Compute(DirFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    return new(function);
  }

  /// <summary>The values live on entry to a block, its own parameters among them, in value order.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The values.</returns>
  public IReadOnlyList<DirValue> LiveIn(DirBlock block) => Members(this._in[this.Check(block)]);

  /// <summary>The values live at the end of a block, past the arguments of its edges, in value order.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The values.</returns>
  public IReadOnlyList<DirValue> LiveOut(DirBlock block) => Members(this._out[this.Check(block)]);

  /// <summary>Whether a value is live on entry to a block.</summary>
  /// <param name="block">The block.</param>
  /// <param name="value">The value.</param>
  /// <returns><see langword="true"/> when it is.</returns>
  public bool IsLiveIn(DirBlock block, DirValue value) => this.Known(value) && Has(this._in[this.Check(block)], value);

  /// <summary>Whether a value is live at the end of a block.</summary>
  /// <param name="block">The block.</param>
  /// <param name="value">The value.</param>
  /// <returns><see langword="true"/> when it is.</returns>
  public bool IsLiveOut(DirBlock block, DirValue value) => this.Known(value) && Has(this._out[this.Check(block)], value);

  private static void Set(ulong[] set, DirValue value) => set[value.Index >> 6] |= 1UL << (value.Index & 63);

  private static bool Has(ulong[] set, DirValue value) => (set[value.Index >> 6] & (1UL << (value.Index & 63))) != 0;

  private static List<DirValue> Members(ulong[] set) {
    var members = new List<DirValue>();
    for (var word = 0; word < set.Length; ++word)
      for (var bits = set[word]; bits != 0; bits &= bits - 1)
        members.Add(new DirValue((word << 6) + BitOperations.TrailingZeroCount(bits)));

    return members;
  }

  private bool Known(DirValue value) => value.Index >= 0 && value.Index < this._values;

  private int Check(DirBlock block) {
    ArgumentOutOfRangeException.ThrowIfNegative(block.Index, nameof(block));
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(block.Index, this._in.Length, nameof(block));
    return block.Index;
  }

}
