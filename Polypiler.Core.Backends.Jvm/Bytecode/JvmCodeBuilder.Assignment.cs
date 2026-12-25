using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Backends.Jvm.Bytecode;

internal sealed partial class JvmCodeBuilder {

  /// <summary>Finds which allocated locals are written on every path to a place (#3119).</summary>
  /// <remarks>
  /// A set holds one bit per allocated local. The set of a block starts full and only loses bits, once for every path
  /// that comes in without the write, so the passes end; the set of a block nothing reaches stays full.
  /// </remarks>
  private sealed class LocalAssignment {

    private readonly JvmCodeBuilder _code;
    private readonly Dictionary<int, int> _localOfSlot = [];
    private readonly SortedDictionary<int, ulong[]> _assignedAt = [];
    private readonly Queue<int> _open = [];
    private readonly HashSet<int> _reached = [];
    private readonly ulong[] _readBeforeWrite;

    public LocalAssignment(JvmCodeBuilder code) {
      this._code = code;
      var words = (code._allocatedLocals.Count + 63) / 64;
      this._readBeforeWrite = new ulong[words];
      for (var i = 0; i < code._allocatedLocals.Count; ++i)
        this._localOfSlot.Add(code._allocatedLocals[i].Slot, i);

      foreach (var start in this.BlockStarts())
        this._assignedAt.TryAdd(start, [.. Enumerable.Repeat(ulong.MaxValue, words)]);

      this.Reach(0, new ulong[words]);
      while (this._open.TryDequeue(out var start))
        this.Pass(start);
    }

    /// <summary>Whether some path reads the local before it writes it, so that it needs its zero at the start.</summary>
    public bool IsReadBeforeWrite(int local) => Contains(this._readBeforeWrite, local);

    /// <summary>Whether the local holds a value of its type at the start of a block, its zero included.</summary>
    public bool IsAssignedAt(int instruction, int local) => Contains(this._assignedAt[instruction], local) || this.IsReadBeforeWrite(local);

    private static bool Contains(ulong[] set, int local) => (set[local / 64] >> (local % 64) & 1) != 0;

    private static void Add(ulong[] set, int local) => set[local / 64] |= 1UL << (local % 64);

    private IEnumerable<int> BlockStarts() {
      yield return 0;
      foreach (var label in this._code._labels.Where(label => label.InstructionIndex >= 0))
        yield return label.InstructionIndex;
      foreach (var condition in this._code._conditions.Keys)
        yield return condition + 1;
    }

    private void Pass(int start) {
      var assigned = (ulong[])this._assignedAt[start].Clone();
      // An instruction may throw before it writes: the handler sees what the block started with. A range starts a block.
      foreach (var (from, to, handler, _) in this._code._exceptions)
        if (from.InstructionIndex <= start && start < to.InstructionIndex)
          this.Reach(handler.InstructionIndex, assigned);

      for (var index = start; index < this._code._instructions.Count; ++index) {
        if (index > start && this._assignedAt.ContainsKey(index)) {
          this.Reach(index, assigned);
          return;
        }

        var instruction = this._code._instructions[index];
        if (instruction.LocalAccess is { } access && this._localOfSlot.TryGetValue(access.Slot, out var local)) {
          if (access.IsWrite)
            Add(assigned, local);
          else if (!Contains(assigned, local))
            Add(this._readBeforeWrite, local);
        }

        foreach (var target in instruction.Targets)
          this.Reach(target.InstructionIndex, assigned);
        if (instruction.EndsFlow)
          return;
      }
    }

    private void Reach(int start, ulong[] assigned) {
      var known = this._assignedAt[start];
      var changed = this._reached.Add(start);
      for (var i = 0; i < known.Length; ++i) {
        var both = known[i] & assigned[i];
        changed |= both != known[i];
        known[i] = both;
      }

      if (changed)
        this._open.Enqueue(start);
    }

  }

}
