using System.Collections.Generic;
using Polypiler.Core.IR;

namespace DirSpike;

/// <summary>The kinds of instruction the prototype knows; every operation means what the tree's node of the same name means.</summary>
public enum Op { Const, Binary, Unary, Convert, Opaque }

/// <summary>An instruction as a reader sees it, whatever the form stores.</summary>
public readonly record struct Inst(int Value, Op Op, IrType Type, int[] Args, object? Payload);

/// <summary>An edge of a terminator: its target and the arguments it passes to the target's parameters.</summary>
public readonly record struct Edge(int Target, int[] Args);

/// <summary>The kinds of terminator.</summary>
public enum TermKind { None, Jump, Branch, Switch, Return, Trap }

/// <summary>A terminator as a reader sees it. A switch has one label per edge but the last, which is the default.</summary>
public readonly record struct Term(TermKind Kind, int Value, Edge[] Edges, long[] Labels);

/// <summary>
/// What the shared SSA construction and constant propagation need of a representation. Option 1 (mutable
/// arena) and option 3 (immutable records with an index side table) each implement it.
/// </summary>
public interface IDirForm {
  string Name { get; }
  int NewBlock();
  int AddParam(int block, IrType type);
  int Append(int block, Op op, IrType type, int[] args, object? payload);
  void Terminate(int block, Term term);
  void AddEdgeArg(int block, int edge, int value);
  void ReplaceUses(int value, int replacement);
  void RemoveParam(int block, int index);
  void SetInstruction(int block, int index, Op op, object? payload, int[] args);
  void SetTerminator(int block, Term term);
  int BlockCount { get; }
  IReadOnlyList<(int Pred, int Edge)> Preds(int block);
  IReadOnlyList<int> Params(int block);
  IrType TypeOf(int value);
  int InstructionCount(int block);
  Inst Instruction(int block, int index);
  Term Terminator(int block);
  /// <summary>The value an alias or a replaced value stands for now.</summary>
  int Resolve(int value);
  /// <summary>Called once when construction is complete; option 3 freezes its builder state here.</summary>
  void Freeze();
}
