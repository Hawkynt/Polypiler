using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Backends.Jvm.Bytecode;

/// <summary>
/// A place where a method returns to its caller and goes on when it is called again (#4400): where it leaves, the code that a
/// new call enters by, and the place behind the return where it goes on.
/// </summary>
/// <param name="Leave">In front of the code that notes the place and returns.</param>
/// <param name="Enter">The code a new call jumps to, which ends with the jump to <paramref name="Resume"/>.</param>
/// <param name="Resume">Behind the return.</param>
internal sealed record JvmSuspension(JvmLabel Leave, JvmLabel Enter, JvmLabel Resume);

internal sealed partial class JvmCodeBuilder {

  /// <summary>Starts a suspension at the current place, whose operand stack has to be empty.</summary>
  public JvmSuspension BeginSuspension() {
    if (this._stack.Count > 0)
      throw new InvalidOperationException("A method cannot leave with values on its operand stack.");

    var suspension = new JvmSuspension(this.DefineLabel(), this.DefineLabel(), this.DefineLabel());
    this.MarkLabel(suspension.Leave);
    return suspension;
  }

  /// <summary>Goes on behind the return of a suspension, which only the jump of <see cref="EmitEntry"/> reaches.</summary>
  public void MarkResumption(JvmSuspension suspension) {
    suspension.Resume.ExpectedStack = [];
    this.MarkLabel(suspension.Resume);
  }

  /// <summary>Writes the code a new call enters a suspension by.</summary>
  public void EmitEntry(JvmSuspension suspension) {
    this.MarkLabel(suspension.Enter);
    this.EmitGoto(suspension.Resume);
  }

  /// <summary>
  /// Keeps the locals over the suspensions of a finished method of an object: each that is read behind one before it is
  /// written goes into a field in front of the return and comes back at the entry.
  /// </summary>
  /// <param name="suspensions">The suspensions.</param>
  /// <param name="field">The reference of the field for a slot and its type, asked for only where the local is kept.</param>
  public void KeepLocals(IReadOnlyList<JvmSuspension> suspensions, Func<ushort, VType, ushort> field) {
    var live = this.LiveAtLabels(suspensions);
    var added = new List<(int Index, List<Instruction> Code)>();
    foreach (var suspension in suspensions) {
      var kept = live[suspension.Resume.InstructionIndex];
      List<Instruction> saving = [], restoring = [];
      for (var i = 0; i < this._allocatedLocals.Count; ++i) {
        if ((kept[i / 64] >> (i % 64) & 1) == 0)
          continue;

        var (slot, type) = this._allocatedLocals[i];
        var reference = field((ushort)slot, type);
        saving.Add(Instruction.Op(JvmOpcode.Aload0));
        saving.Add(LoadOf((ushort)slot, type));
        saving.Add(Instruction.U2(JvmOpcode.Putfield, reference));
        restoring.Add(Instruction.Op(JvmOpcode.Aload0));
        restoring.Add(Instruction.U2(JvmOpcode.Getfield, reference));
        restoring.Add(StoreOf((ushort)slot, type));
        this._maxStack = Math.Max(this._maxStack, 1 + type.Slots);
      }

      added.Add((suspension.Leave.InstructionIndex, saving));
      added.Add((suspension.Enter.InstructionIndex, restoring));
    }

    foreach (var (index, code) in added.OrderByDescending(entry => entry.Index))
      this.Insert(index, code);
  }

  /// <summary>Inserts instructions behind the labels of a place.</summary>
  private void Insert(int index, List<Instruction> code) {
    this._instructions.InsertRange(index, code);
    foreach (var label in this._labels.Where(label => label.InstructionIndex > index))
      label.InstructionIndex += code.Count;

    var conditions = this._conditions.ToList();
    this._conditions.Clear();
    foreach (var (at, state) in conditions)
      this._conditions.Add(at >= index ? at + code.Count : at, state);
  }

  /// <summary>
  /// The allocated locals, one bit for each, that some path from a label reads before it writes them, by the place of the
  /// label. A suspension reads in front of its return what is read behind it. A set starts empty and only grows, so the passes end.
  /// </summary>
  private Dictionary<int, ulong[]> LiveAtLabels(IReadOnlyList<JvmSuspension> suspensions) {
    var words = (this._allocatedLocals.Count + 63) / 64;
    var localOfSlot = Enumerable.Range(0, this._allocatedLocals.Count).ToDictionary(i => this._allocatedLocals[i].Slot);
    var live = this._labels.Where(label => label.InstructionIndex >= 0).Select(label => label.InstructionIndex).Distinct().ToDictionary(index => index, _ => new ulong[words]);
    var ranges = this._exceptions.Where(range => range.End.InstructionIndex > range.Start.InstructionIndex).ToList();
    var resumed = suspensions.ToLookup(suspension => suspension.Leave.InstructionIndex, suspension => suspension.Resume.InstructionIndex);
    bool changed;
    do {
      changed = false;
      var current = new ulong[words];
      for (var index = this._instructions.Count - 1; index >= 0; --index) {
        var instruction = this._instructions[index];
        if (instruction.EndsFlow)
          Array.Clear(current);
        foreach (var target in instruction.Targets)
          Join(current, live[target.InstructionIndex]);
        if (instruction.LocalAccess is { } access && localOfSlot.TryGetValue(access.Slot, out var local)) {
          if (access.IsWrite)
            current[local / 64] &= ~(1UL << (local % 64));
          else
            current[local / 64] |= 1UL << (local % 64);
        }

        // An instruction may throw before it writes.
        foreach (var (start, end, handler, _) in ranges)
          if (start.InstructionIndex <= index && index < end.InstructionIndex)
            Join(current, live[handler.InstructionIndex]);
        foreach (var resume in resumed[index])
          Join(current, live[resume]);
        if (live.TryGetValue(index, out var known))
          changed |= Join(known, current);
      }
    } while (changed);

    return live;

    static bool Join(ulong[] set, ulong[] other) {
      var grown = false;
      for (var i = 0; i < set.Length; ++i) {
        grown |= (other[i] & ~set[i]) != 0;
        set[i] |= other[i];
      }

      return grown;
    }
  }

}
