using System;
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace DirSpike;

/// <summary>
/// Option 1: block parameters in a mutable arena, after Cranelift's <c>DataFlowGraph</c>. A value is an
/// index; an instruction's result is its own index; replacing a value records an alias, resolved on read.
/// </summary>
public sealed class Arena : IDirForm {

  private sealed class BlockData {
    public readonly List<int> Params = [];
    public readonly List<int> Insts = [];
    public Term Term = new(TermKind.None, -1, [], []);
    public readonly List<(int Pred, int Edge)> Preds = [];
  }

  private readonly List<IrType> _types = [];
  private readonly List<int> _alias = [];
  private readonly List<Op> _op = [];
  private readonly List<int[]> _args = [];
  private readonly List<object?> _payload = [];
  private readonly List<BlockData> _blocks = [];

  public string Name => "arena";

  public int BlockCount => this._blocks.Count;

  private int NewValue(IrType type, Op op, int[] args, object? payload) {
    this._types.Add(type);
    this._alias.Add(-1);
    this._op.Add(op);
    this._args.Add(args);
    this._payload.Add(payload);
    return this._types.Count - 1;
  }

  public int NewBlock() {
    this._blocks.Add(new BlockData());
    return this._blocks.Count - 1;
  }

  public int AddParam(int block, IrType type) {
    var value = this.NewValue(type, Op.Opaque, [], "param");
    this._blocks[block].Params.Add(value);
    return value;
  }

  public int Append(int block, Op op, IrType type, int[] args, object? payload) {
    var value = this.NewValue(type, op, args, payload);
    this._blocks[block].Insts.Add(value);
    return value;
  }

  public void Terminate(int block, Term term) => this.SetTerminator(block, term);

  public void SetTerminator(int block, Term term) {
    var data = this._blocks[block];
    for (var e = 0; e < data.Term.Edges.Length; ++e)
      this._blocks[data.Term.Edges[e].Target].Preds.Remove((block, e));
    data.Term = term;
    for (var e = 0; e < term.Edges.Length; ++e)
      this._blocks[term.Edges[e].Target].Preds.Add((block, e));
  }

  public void AddEdgeArg(int block, int edge, int value) {
    var data = this._blocks[block];
    var old = data.Term.Edges[edge];
    var args = new int[old.Args.Length + 1];
    old.Args.CopyTo(args, 0);
    args[^1] = value;
    data.Term.Edges[edge] = old with { Args = args };
  }

  public void ReplaceUses(int value, int replacement) => this._alias[value] = replacement;

  public int Resolve(int value) {
    var root = value;
    while (this._alias[root] >= 0)
      root = this._alias[root];
    while (this._alias[value] >= 0 && this._alias[value] != root) {
      var next = this._alias[value];
      this._alias[value] = root;
      value = next;
    }
    return root;
  }

  public void RemoveParam(int block, int index) {
    var data = this._blocks[block];
    data.Params.RemoveAt(index);
    foreach (var (pred, edge) in data.Preds) {
      var term = this._blocks[pred].Term;
      var old = term.Edges[edge];
      var args = new int[old.Args.Length - 1];
      for (int i = 0, j = 0; i < old.Args.Length; ++i)
        if (i != index)
          args[j++] = old.Args[i];
      term.Edges[edge] = old with { Args = args };
    }
  }

  public void SetInstruction(int block, int index, Op op, object? payload, int[] args) {
    var value = this._blocks[block].Insts[index];
    this._op[value] = op;
    this._payload[value] = payload;
    this._args[value] = args;
  }

  public IReadOnlyList<int> Params(int block) => this._blocks[block].Params;

  public IReadOnlyList<(int Pred, int Edge)> Preds(int block) => this._blocks[block].Preds;

  public IrType TypeOf(int value) => this._types[value];

  public int InstructionCount(int block) => this._blocks[block].Insts.Count;

  public Inst Instruction(int block, int index) {
    var value = this._blocks[block].Insts[index];
    var args = this._args[value];
    var resolved = new int[args.Length];
    for (var i = 0; i < args.Length; ++i)
      resolved[i] = this.Resolve(args[i]);
    return new Inst(value, this._op[value], this._types[value], resolved, this._payload[value]);
  }

  public Term Terminator(int block) {
    var term = this._blocks[block].Term;
    var edges = new Edge[term.Edges.Length];
    for (var e = 0; e < edges.Length; ++e) {
      var args = term.Edges[e].Args;
      var resolved = new int[args.Length];
      for (var i = 0; i < args.Length; ++i)
        resolved[i] = this.Resolve(args[i]);
      edges[e] = new Edge(term.Edges[e].Target, resolved);
    }
    return term with { Value = term.Value < 0 ? -1 : this.Resolve(term.Value), Edges = edges };
  }

  public void Freeze() { }

  /// <summary>The raw state an immutable form is built from.</summary>
  internal IEnumerable<(IReadOnlyList<int> Params, IReadOnlyList<int> Insts, Term Term)> RawBlocks() {
    foreach (var block in this._blocks)
      yield return (block.Params, block.Insts, block.Term);
  }

  internal int ValueCount => this._types.Count;

  internal (Op Op, int[] Args, object? Payload) Raw(int value) => (this._op[value], this._args[value], this._payload[value]);

}
