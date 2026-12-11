using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.IR;

namespace DirSpike;

/// <summary>An immutable instruction, as the tree's records are immutable.</summary>
public sealed record InstRec(int Value, Op Op, IrType Type, ImmutableArray<int> Args, object? Payload);

/// <summary>An immutable edge.</summary>
public sealed record EdgeRec(int Target, ImmutableArray<int> Args);

/// <summary>An immutable terminator.</summary>
public sealed record TermRec(TermKind Kind, int Value, ImmutableArray<EdgeRec> Edges, ImmutableArray<long> Labels);

/// <summary>An immutable block with its parameters.</summary>
public sealed record BlockRec(ImmutableArray<int> Params, ImmutableArray<InstRec> Insts, TermRec Term);

/// <summary>
/// Option 3: block parameters in immutable records, with an index side table for identity and uses. It is
/// built through a mutable builder (the arena) and frozen, as the tree is built by a frontend and then
/// never changed in place; every rewrite after that makes new records and new side tables.
/// </summary>
public sealed class Records : IDirForm {

  private readonly Arena _builder = new();
  private bool _frozen;
  private ImmutableList<BlockRec> _blocks = [];
  private ImmutableDictionary<int, IrType> _types = ImmutableDictionary<int, IrType>.Empty;
  private ImmutableDictionary<int, ImmutableHashSet<int>> _users = ImmutableDictionary<int, ImmutableHashSet<int>>.Empty;
  private ImmutableDictionary<int, ImmutableList<(int Pred, int Edge)>> _preds = ImmutableDictionary<int, ImmutableList<(int, int)>>.Empty;

  public string Name => "records";

  public int BlockCount => this._frozen ? this._blocks.Count : this._builder.BlockCount;

  public int NewBlock() => this._builder.NewBlock();

  public int AddParam(int block, IrType type) => this._builder.AddParam(block, type);

  public int Append(int block, Op op, IrType type, int[] args, object? payload) => this._builder.Append(block, op, type, args, payload);

  public void Terminate(int block, Term term) => this._builder.Terminate(block, term);

  public void AddEdgeArg(int block, int edge, int value) => this._builder.AddEdgeArg(block, edge, value);

  public void Freeze() {
    var types = ImmutableDictionary.CreateBuilder<int, IrType>();
    var users = new Dictionary<int, HashSet<int>>();
    var preds = new Dictionary<int, List<(int, int)>>();
    var blocks = ImmutableList.CreateBuilder<BlockRec>();
    var b = 0;
    foreach (var (parameters, insts, term) in this._builder.RawBlocks()) {
      foreach (var p in parameters)
        types[p] = this._builder.TypeOf(p);
      var records = ImmutableArray.CreateBuilder<InstRec>(insts.Count);
      foreach (var value in insts) {
        var (op, args, payload) = this._builder.Raw(value);
        var resolved = args.Select(this._builder.Resolve).ToImmutableArray();
        foreach (var arg in resolved)
          Use(users, arg, b);
        types[value] = this._builder.TypeOf(value);
        records.Add(new InstRec(value, op, this._builder.TypeOf(value), resolved, payload));
      }
      var resolvedTerm = this._builder.Terminator(b);
      if (resolvedTerm.Value >= 0)
        Use(users, resolvedTerm.Value, b);
      var edges = ImmutableArray.CreateBuilder<EdgeRec>(resolvedTerm.Edges.Length);
      for (var e = 0; e < resolvedTerm.Edges.Length; ++e) {
        var edge = resolvedTerm.Edges[e];
        foreach (var arg in edge.Args)
          Use(users, arg, b);
        if (!preds.TryGetValue(edge.Target, out var list))
          preds[edge.Target] = list = [];
        list.Add((b, e));
        edges.Add(new EdgeRec(edge.Target, [.. edge.Args]));
      }
      blocks.Add(new BlockRec([.. parameters], records.MoveToImmutable(), new TermRec(resolvedTerm.Kind, resolvedTerm.Value, edges.MoveToImmutable(), [.. resolvedTerm.Labels])));
      ++b;
    }
    this._blocks = blocks.ToImmutable();
    this._types = types.ToImmutable();
    this._users = users.ToImmutableDictionary(pair => pair.Key, pair => pair.Value.ToImmutableHashSet());
    this._preds = preds.ToImmutableDictionary(pair => pair.Key, pair => pair.Value.ToImmutableList());
    this._frozen = true;
  }

  private static void Use(Dictionary<int, HashSet<int>> users, int value, int block) {
    if (!users.TryGetValue(value, out var set))
      users[value] = set = [];
    set.Add(block);
  }

  private static ImmutableArray<int> Substitute(ImmutableArray<int> args, int value, int replacement) {
    if (!args.Contains(value))
      return args;
    var builder = args.ToBuilder();
    for (var i = 0; i < builder.Count; ++i)
      if (builder[i] == value)
        builder[i] = replacement;
    return builder.MoveToImmutable();
  }

  public void ReplaceUses(int value, int replacement) {
    if (!this._frozen) {
      this._builder.ReplaceUses(value, replacement);
      return;
    }
    if (!this._users.TryGetValue(value, out var blocks))
      return;
    foreach (var b in blocks) {
      var block = this._blocks[b];
      var insts = block.Insts.Select(inst => inst.Args.Contains(value) ? inst with { Args = Substitute(inst.Args, value, replacement) } : inst).ToImmutableArray();
      var term = block.Term with {
        Value = block.Term.Value == value ? replacement : block.Term.Value,
        Edges = [.. block.Term.Edges.Select(edge => edge.Args.Contains(value) ? edge with { Args = Substitute(edge.Args, value, replacement) } : edge)]
      };
      this._blocks = this._blocks.SetItem(b, block with { Insts = insts, Term = term });
    }
    var merged = this._users.TryGetValue(replacement, out var existing) ? existing.Union(blocks) : blocks;
    this._users = this._users.Remove(value).SetItem(replacement, merged);
  }

  public int Resolve(int value) => this._frozen ? value : this._builder.Resolve(value);

  public void RemoveParam(int block, int index) {
    if (!this._frozen) {
      this._builder.RemoveParam(block, index);
      return;
    }
    var data = this._blocks[block];
    this._blocks = this._blocks.SetItem(block, data with { Params = data.Params.RemoveAt(index) });
    foreach (var (pred, edge) in this._preds.GetValueOrDefault(block, [])) {
      var p = this._blocks[pred];
      var old = p.Term.Edges[edge];
      this._blocks = this._blocks.SetItem(pred, p with { Term = p.Term with { Edges = p.Term.Edges.SetItem(edge, old with { Args = old.Args.RemoveAt(index) }) } });
    }
  }

  public void SetInstruction(int block, int index, Op op, object? payload, int[] args) {
    var data = this._blocks[block];
    var inst = data.Insts[index];
    this._blocks = this._blocks.SetItem(block, data with { Insts = data.Insts.SetItem(index, inst with { Op = op, Payload = payload, Args = [.. args] }) });
  }

  public void SetTerminator(int block, Term term) {
    var data = this._blocks[block];
    for (var e = 0; e < data.Term.Edges.Length; ++e) {
      var target = data.Term.Edges[e].Target;
      this._preds = this._preds.SetItem(target, this._preds.GetValueOrDefault(target, []).Remove((block, e)));
    }
    for (var e = 0; e < term.Edges.Length; ++e) {
      var target = term.Edges[e].Target;
      this._preds = this._preds.SetItem(target, this._preds.GetValueOrDefault(target, []).Add((block, e)));
    }
    var edges = term.Edges.Select(edge => new EdgeRec(edge.Target, [.. edge.Args])).ToImmutableArray();
    this._blocks = this._blocks.SetItem(block, data with { Term = new TermRec(term.Kind, term.Value, edges, [.. term.Labels]) });
  }

  public IReadOnlyList<(int Pred, int Edge)> Preds(int block) => this._frozen ? this._preds.GetValueOrDefault(block, []) : this._builder.Preds(block);

  public IReadOnlyList<int> Params(int block) => this._frozen ? this._blocks[block].Params : this._builder.Params(block);

  public IrType TypeOf(int value) => this._frozen ? this._types[value] : this._builder.TypeOf(value);

  public int InstructionCount(int block) => this._frozen ? this._blocks[block].Insts.Length : this._builder.InstructionCount(block);

  public Inst Instruction(int block, int index) {
    if (!this._frozen)
      return this._builder.Instruction(block, index);
    var inst = this._blocks[block].Insts[index];
    return new Inst(inst.Value, inst.Op, inst.Type, [.. inst.Args], inst.Payload);
  }

  public Term Terminator(int block) {
    if (!this._frozen)
      return this._builder.Terminator(block);
    var term = this._blocks[block].Term;
    return new Term(term.Kind, term.Value, [.. term.Edges.Select(edge => new Edge(edge.Target, [.. edge.Args]))], [.. term.Labels]);
  }

}
