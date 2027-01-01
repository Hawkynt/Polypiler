using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// Structures a DIR function into the tree, which every backend prints.
/// <para>
/// A reducible graph is structured by the dominator-tree algorithm of Ramsey, "Beyond Relooper: recursive
/// translation of unstructured control flow to structured control flow" (ICFP 2022): a block's code is
/// followed, in blocks, by its children in the dominator tree that two forward edges reach (merge blocks),
/// latest first; a loop header heads an endless loop; an edge back to a header continues it, an edge to a
/// merge block leaves the block that the merge block follows, and any other edge inlines its target, which
/// only it reaches. The tree has no labels: a block is <c>do { … } while (false)</c>, and an exit past an
/// inner loop or switch sets an exit local, leaves the inner construct and is taken again after it.
/// </para>
/// <para>
/// An irreducible graph, a function whose structured form exceeds the size budget, and one whose constructs
/// nest deeper than <see cref="MaxNesting"/>, become one dispatch loop, <c>while (true) switch (label)</c>,
/// with <c>PLY4103</c>. Block parameters become locals: an edge copies its arguments into them in parallel,
/// sequenced so that no copy reads a local another one already overwrote. Every other value is a local assigned once by its instruction; constants are inline.
/// </para>
/// </summary>
public static class DirToTree {

  /// <summary>The units of the size budget per instruction, as the rule stage counts them.</summary>
  public const int UnitsPerInstruction = 64;

  /// <summary>The units of the size budget on top of those of the instructions.</summary>
  public const int BaseUnits = 10_000;

  /// <summary>The deepest nesting of constructs the structured form may have; deeper, the dispatch form is used, which every tree walker takes without deep recursion.</summary>
  public const int MaxNesting = 256;

  private sealed class TooDeepException : Exception;

  /// <summary>Structures a function.</summary>
  /// <param name="function">The function; every block reachable from the entry has a terminator, none an indirect jump.</param>
  /// <param name="diagnostics">Receives <c>PLY4103</c> when the function is structured through a dispatch loop; <see langword="null"/> to drop it.</param>
  /// <param name="constants">
  /// The constants of the module of the function: a table the entry block makes of the values of one of them, and
  /// which is only read, is read as that constant again rather than made on every call. None by default.
  /// </param>
  /// <returns>The function in the tree.</returns>
  /// <exception cref="ArgumentException">A reachable block has no terminator, or ends in an indirect jump, which only recovery resolves.</exception>
  public static IrFunction Structure(DirFunction function, ICollection<Diagnostic>? diagnostics = null, IReadOnlyList<IrModuleConst>? constants = null) {
    ArgumentNullException.ThrowIfNull(function);
    constants ??= [];
    var graph = new Graph(function);
    if (!graph.IsReducible)
      return Dispatched(function, graph, "an irreducible loop", diagnostics, constants);

    IrFunction structured;
    try {
      structured = new Structurer(function, graph, constants).Build();
    } catch (TooDeepException) {
      return Dispatched(function, graph, $"constructs nested deeper than {MaxNesting}", diagnostics, constants);
    }

    var budget = UnitsPerInstruction * (long)graph.Instructions + BaseUnits;
    var size = Size(structured);
    return size > budget
      ? Dispatched(function, graph, $"{size} units over the size budget of {budget}", diagnostics, constants)
      : structured;
  }

  private static IrFunction Dispatched(DirFunction function, Graph graph, string reason, ICollection<Diagnostic>? diagnostics, IReadOnlyList<IrModuleConst> constants) {
    diagnostics?.Add(DataFlowDiagnostics.DispatchedFor(function.Name, reason));
    return new Dispatcher(function, graph, constants).Build();
  }

  /// <summary>The size of a function in units: one per node of the tree, statement or expression.</summary>
  internal static long Size(IrFunction function) => CountNodes(function.Body);

  private static long CountNodes(IrStmt statement)
    => 1 + IrTree.Expressions(statement).Sum(expression => (long)IrTree.Nodes(expression).Count())
      + (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).Sum(CountNodes);

  /// <summary>The blocks reachable from the entry, in reverse postorder, with their dominators.</summary>
  private sealed class Graph {

    public Graph(DirFunction function) {
      this.Function = function;
      var order = new List<DirBlock>();
      var visited = new HashSet<DirBlock>();
      var stack = new Stack<(DirBlock Block, int Next)>();
      visited.Add(function.Entry);
      stack.Push((function.Entry, 0));
      while (stack.Count > 0) {
        var (block, next) = stack.Pop();
        var edges = this.Edges(block);
        if (next < edges.Count) {
          stack.Push((block, next + 1));
          if (visited.Add(edges[next].Target))
            stack.Push((edges[next].Target, 0));
          continue;
        }

        order.Add(block);
      }

      order.Reverse();
      this.Order = order;
      for (var index = 0; index < order.Count; ++index)
        this.Number[order[index]] = index;

      this.Dominators();
      foreach (var block in order) {
        this.Children[block] = [];
        this.Instructions += function.InstructionsOf(block).Count;
      }

      foreach (var block in order.Skip(1))
        this.Children[this.Immediate[block]].Add(block);

      foreach (var block in order)
        foreach (var edge in this.Edges(block)) {
          if (this.Number[edge.Target] > this.Number[block])
            this.Forward[edge.Target] = this.Forward.GetValueOrDefault(edge.Target) + 1;
          else if (this.Dominates(edge.Target, block))
            this.Headers.Add(edge.Target);
          else
            this.IsReducible = false;
        }
    }

    public DirFunction Function { get; }

    public IReadOnlyList<DirBlock> Order { get; }

    public Dictionary<DirBlock, int> Number { get; } = [];

    public Dictionary<DirBlock, DirBlock> Immediate { get; } = [];

    public Dictionary<DirBlock, List<DirBlock>> Children { get; } = [];

    public Dictionary<DirBlock, int> Forward { get; } = [];

    public HashSet<DirBlock> Headers { get; } = [];

    public bool IsReducible { get; } = true;

    public long Instructions { get; }

    public bool IsMerge(DirBlock block) => this.Forward.GetValueOrDefault(block) >= 2;

    /// <summary>The reachable blocks each edge comes from, per block.</summary>
    public Dictionary<DirBlock, List<DirBlock>> Predecessors { get; } = [];

    /// <summary>The natural loop of a header: the header and every block that reaches an edge back to it without passing it.</summary>
    public HashSet<DirBlock> LoopOf(DirBlock header) {
      var loop = new HashSet<DirBlock> { header };
      var pending = new Stack<DirBlock>(this.Predecessors[header].Where(predecessor => this.Number[predecessor] >= this.Number[header] && predecessor != header));
      while (pending.Count > 0)
        if (pending.Pop() is var block && loop.Add(block))
          foreach (var predecessor in this.Predecessors[block])
            pending.Push(predecessor);
      return loop;
    }

    public IReadOnlyList<DirEdge> Edges(DirBlock block) {
      var terminator = this.Function.TerminatorOf(block)
        ?? throw new ArgumentException($"The block {this.Function.NameOf(block) ?? block.ToString()} of '{this.Function.Name}' has no terminator.", nameof(block));
      return terminator is DirIndirectJump
        ? throw new ArgumentException($"'{this.Function.Name}' ends a block in an indirect jump, which recovery resolves before the function is structured.", nameof(block))
        : terminator.Edges;
    }

    public bool Dominates(DirBlock dominator, DirBlock block) {
      while (true) {
        if (block == dominator)
          return true;
        if (block == this.Function.Entry)
          return false;
        block = this.Immediate[block];
      }
    }

    /// <summary>Cooper, Harvey and Kennedy, "A Simple, Fast Dominance Algorithm" (2001), over the reverse postorder.</summary>
    private void Dominators() {
      var predecessors = this.Predecessors;
      foreach (var block in this.Order)
        predecessors[block] = [];
      foreach (var block in this.Order)
        foreach (var edge in this.Edges(block))
          predecessors[edge.Target].Add(block);

      var entry = this.Function.Entry;
      this.Immediate[entry] = entry;
      for (var changed = true; changed;) {
        changed = false;
        foreach (var block in this.Order.Skip(1)) {
          DirBlock? chosen = null;
          foreach (var predecessor in predecessors[block].Where(this.Immediate.ContainsKey))
            chosen = chosen is { } known ? this.Intersect(predecessor, known) : predecessor;

          if (this.Immediate.TryGetValue(block, out var old) && old == chosen!.Value)
            continue;

          this.Immediate[block] = chosen!.Value;
          changed = true;
        }
      }
    }

    private DirBlock Intersect(DirBlock first, DirBlock second) {
      while (first != second) {
        while (this.Number[first] > this.Number[second])
          first = this.Immediate[first];
        while (this.Number[second] > this.Number[first])
          second = this.Immediate[second];
      }

      return first;
    }

  }

  /// <summary>What the two forms share: the locals of the values, the translation of instructions and the parallel copies of edges.</summary>
  private abstract class Lowering {

    private readonly Dictionary<DirValue, IrLocal> _locals = [];
    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly List<IrLocal> _declared = [];
    private readonly List<IrLocal> _parameters = [];

    /// <summary>The instructions whose value nothing reads, written as expression statements.</summary>
    private readonly HashSet<DirValue> _unused;

    /// <summary>The parameters of blocks one edge reaches, by the argument that edge passes.</summary>
    private readonly Dictionary<DirValue, DirValue> _aliases = [];

    /// <summary>The values written in their one use, the terminator of their block, rather than as locals.</summary>
    private readonly HashSet<DirValue> _inline = [];

    /// <summary>The name of each value that becomes a local.</summary>
    private readonly Dictionary<DirValue, string> _names = [];

    /// <summary>
    /// The regions of one element of a number, read and written at index 0 and pinned whole: the memory of a
    /// local whose address is taken, which is that local again, its pin the address of the local.
    /// </summary>
    private readonly HashSet<DirValue> _cells = [];

    /// <summary>The tables of constants the function makes in its entry block and only reads, by the constant of the module each one equals.</summary>
    private readonly Dictionary<DirValue, IrModuleConst> _tables = [];

    /// <summary>The instructions that are no statement: the tables, and the regions of one element only read, with their reads.</summary>
    private readonly HashSet<DirValue> _dropped = [];

    protected Lowering(DirFunction function, Graph graph, IReadOnlyList<IrModuleConst> constants) {
      this.Source = function;
      this.Graph = graph;
      foreach (var parameter in function.Parameters)
        this._parameters.Add(this.LocalOf(parameter, declare: false));

      // A parameter of a block one edge reaches is that edge's argument: it needs no local and no copy.
      var reaching = new Dictionary<DirBlock, List<DirEdge>>();
      foreach (var block in graph.Order)
        foreach (var edge in function.TerminatorOf(block)!.Edges)
          (reaching.TryGetValue(edge.Target, out var edges) ? edges : reaching[edge.Target] = []).Add(edge);
      foreach (var (block, edges) in reaching)
        if (edges.Count == 1 && block != function.Entry)
          for (var index = 0; index < edges[0].Arguments.Count; ++index)
            this._aliases[function.ParametersOf(block)[index]] = edges[0].Arguments[index];

      this.Regions(constants);

      // The reads of each value, through aliases; an argument an alias stands for is no read of its own.
      var uses = new Dictionary<DirValue, int>();
      void Use(DirValue value) {
        value = this.Resolved(value);
        uses[value] = uses.GetValueOrDefault(value) + 1;
      }

      foreach (var block in graph.Order) {
        foreach (var value in this.Emitted(block))
          foreach (var argument in function.InstructionOf(value).Arguments)
            Use(argument);

        var terminator = function.TerminatorOf(block)!;
        foreach (var operand in Operands(terminator))
          Use(operand);
        foreach (var edge in terminator.Edges)
          for (var index = 0; index < edge.Arguments.Count; ++index)
            if (!this._aliases.ContainsKey(function.ParametersOf(edge.Target)[index]))
              Use(edge.Arguments[index]);
      }

      this._unused = [.. graph.Order.SelectMany(this.Emitted).Where(value => uses.GetValueOrDefault(value) == 0)];

      // An instruction read once, by the one evaluated right after it - the instruction or the terminator
      // that reads it, with only what that one reads in between - is written where it is read: it needs no
      // local. The last instruction of a block may be read so by the terminator ending the code that follows
      // it: its own, or that of a block its jump alone reaches, without instructions of its own; so may the
      // copy into a parameter that the jump ending that code makes of it.
      foreach (var block in graph.Order) {
        var instructions = this.Emitted(block);
        var defined = instructions.ToHashSet();
        var operands = new Stack<DirValue>();
        void Place(DirValue value) {
          foreach (var argument in function.InstructionOf(value).Arguments)
            operands.Push(this.Resolved(argument));
        }

        var index = instructions.Count - 1;
        if (index >= 0 && function.InstructionOf(instructions[index]).Type != IrType.Void && uses.GetValueOrDefault(instructions[index]) == 1) {
          var end = block;
          while (function.TerminatorOf(end) is DirJump { Target.Target: var next } && next != function.Entry && reaching[next].Count == 1 && this.Emitted(next).Count == 0)
            end = next;
          if (Operands(function.TerminatorOf(end)!).Any(operand => this.Resolved(operand) == instructions[index]))
            operands.Push(instructions[index]);
          else if (function.TerminatorOf(end) is DirJump { Target: var edge } && this.CopiedAlone(edge, instructions[index]))
            operands.Push(instructions[index]);
        }

        // Back from the end: each instruction joins the expression being read while it is the operand
        // evaluated last of those not yet placed, read once; else it starts the expression of a statement.
        for (; index >= 0; --index) {
          while (operands.Count > 0 && !defined.Contains(operands.Peek()))
            operands.Pop();
          var value = instructions[index];
          if (operands.Count > 0 && operands.Peek() == value && uses.GetValueOrDefault(value) == 1 && !this._cells.Contains(value)) {
            operands.Pop();
            this._inline.Add(value);
          } else {
            operands.Clear();
          }

          Place(value);
        }
      }

      // Every value that becomes a local is named by its place in reverse postorder: an unnamed one
      // v<place>, a named one by the stem of its name, numbered where two share it; so a function
      // structured again from its own conversion names its locals alike.
      var places = new List<DirValue>();
      foreach (var block in graph.Order) {
        if (block != function.Entry)
          places.AddRange(function.ParametersOf(block).Where(parameter => !this._aliases.ContainsKey(parameter)));
        places.AddRange(this.Emitted(block).Where(value => function.InstructionOf(value).Type != IrType.Void && !this._inline.Contains(value) && !this._unused.Contains(value)));
      }

      var taken = new HashSet<string>(this._parameters.Select(parameter => parameter.Name), StringComparer.Ordinal);
      for (var place = 0; place < places.Count; ++place) {
        var stem = function.NameOf(places[place]) is { } name ? TreeToDir.Stem(name) : "v" + (place + 1);
        var unique = stem;
        for (var count = 1; !taken.Add(unique); ++count)
          unique = $"{stem}_{count}";
        this._names[places[place]] = unique;
      }

      this._taken.UnionWith(taken);
    }

    /// <summary>The instructions of a block that are statements or parts of them.</summary>
    private List<DirValue> Emitted(DirBlock block) => [.. this.Source.InstructionsOf(block).Where(value => !this._dropped.Contains(value))];

    [Flags]
    private enum Access { None = 0, First = 1, Element = 2, Write = 4, Pin = 8, Length = 16, Other = 32 }

    /// <summary>
    /// Finds what the regions an <c>ArrayOf</c> makes are for, by how they are read: a table of constants made
    /// in the entry block, only read - by element, length, as the source of a copy or through a read-only view -
    /// and equal to a constant of the module, is that constant;
    /// a region of one number read at index 0 alone is that number, its reads the value it was made of; one
    /// also written there or pinned whole is the memory of a local whose address is taken, a cell.
    /// </summary>
    private void Regions(IReadOnlyList<IrModuleConst> constants) {
      var function = this.Source;
      var regions = this.Graph.Order.SelectMany(function.InstructionsOf)
        .Where(value => function.InstructionOf(value).Operation is DirIntrinsic { Op: IrIntrinsicOp.ArrayOf })
        .ToDictionary(value => value, _ => Access.None);
      if (regions.Count == 0)
        return;

      bool IsZero(DirValue value) => function.KindOf(value = this.Resolved(value)) == DirValueKind.Constant && function.ConstantBits(value) == 0;
      void Mark(DirValue value, Access access) {
        if (regions.TryGetValue(value = this.Resolved(value), out var known))
          regions[value] = known | access;
      }

      var loads = new List<(DirValue Load, DirValue Region)>();
      foreach (var block in this.Graph.Order) {
        foreach (var value in function.InstructionsOf(block)) {
          var instruction = function.InstructionOf(value);
          var first = instruction.Operation switch {
            DirLoadElement => IsZero(instruction.Arguments[1]) ? Access.First : Access.Element,
            DirStoreElement => Access.Write,
            DirIntrinsic { Op: IrIntrinsicOp.Pin } when instruction.Arguments.Count == 1 => Access.Pin,
            DirArrayLength => Access.Length,
            // Where the tree may read a constant of the module whole, as the verifier lets it: the source of a copy, a read-only view.
            DirIntrinsic { Op: IrIntrinsicOp.ArrayCopy } => Access.Element,
            DirIntrinsic { Op: IrIntrinsicOp.ViewOf } when instruction.Type.Kind is IrTypeKind.ReadOnlySpan or IrTypeKind.ReadOnlyMemory => Access.Element,
            _ => Access.Other
          };
          for (var index = 0; index < instruction.Arguments.Count; ++index)
            Mark(instruction.Arguments[index], index == 0 ? first : Access.Other);
          if (instruction.Operation is DirLoadElement)
            loads.Add((value, this.Resolved(instruction.Arguments[0])));
        }

        var terminator = function.TerminatorOf(block)!;
        foreach (var operand in Operands(terminator))
          Mark(operand, Access.Other);
        foreach (var edge in terminator.Edges)
          for (var index = 0; index < edge.Arguments.Count; ++index)
            if (!this._aliases.ContainsKey(function.ParametersOf(edge.Target)[index]))
              Mark(edge.Arguments[index], Access.Other);
      }

      foreach (var (region, access) in regions) {
        var instruction = function.InstructionOf(region);
        var type = function.TypeOf(region);
        if ((access & ~(Access.First | Access.Element | Access.Length)) == 0 && function.BlockOf(region) == function.Entry
          && instruction.Arguments.All(argument => function.KindOf(argument) == DirValueKind.Constant)
          && constants.FirstOrDefault(constant => constant.Type == type && constant.Values.SequenceEqual(instruction.Arguments.Select(function.ConstantBits))) is { } table) {
          this._tables[region] = table;
          this._dropped.Add(region);
        } else if (instruction.Arguments.Count == 1 && type.Element is { IsNumeric: true } && (access & ~(Access.First | Access.Write | Access.Pin)) == 0) {
          if ((access & (Access.Write | Access.Pin)) != 0) {
            this._cells.Add(region);
            continue;
          }

          this._dropped.Add(region);
          foreach (var (load, _) in loads.Where(load => load.Region == region)) {
            this._aliases[load] = instruction.Arguments[0];
            this._dropped.Add(load);
          }
        }
      }
    }

    /// <summary>The values a terminator reads itself, not on its edges.</summary>
    private static IEnumerable<DirValue> Operands(DirTerminator terminator) => terminator switch {
      DirBranch branch => [branch.Condition],
      DirSwitch choice => [choice.Value],
      DirReturn { Value: { } value } => [value],
      _ => []
    };

    protected DirFunction Source { get; }

    protected Graph Graph { get; }

    /// <summary>A local of the function, declared at its top with the zero of its type where it has one.</summary>
    protected IrLocal NewLocal(string name, IrType type) {
      var unique = name;
      for (var count = 1; !this._taken.Add(unique); ++count)
        unique = $"{name}_{count}";

      var local = new IrLocal(unique, type);
      this._declared.Add(local);
      return local;
    }

    private IrLocal LocalOf(DirValue value, bool declare = true) {
      if (this._locals.TryGetValue(value, out var known))
        return known;

      IrLocal local;
      if (declare) {
        var type = this.Source.TypeOf(value);
        local = new IrLocal(this._names[value], this._cells.Contains(value) ? type.Element! : type);
        this._declared.Add(local);
      } else {
        var name = this.Source.NameOf(value) ?? "p" + value.Index;
        this._taken.Add(name);
        local = new IrLocal(name, this.Source.TypeOf(value));
      }

      this._locals[value] = local;
      return local;
    }

    /// <summary>
    /// Whether the edge copies the value alone among what it reads: one argument is the value, every other
    /// copy of the edge is of a constant, and the value, through the instructions of its block it is computed
    /// from, reads no parameter those copies write. The copies of constants read nothing, so the copy of the
    /// value may run before or after them; it reads the value right after it is computed.
    /// </summary>
    private bool CopiedAlone(DirEdge edge, DirValue value) {
      var parameters = this.Source.ParametersOf(edge.Target);
      var copied = Enumerable.Range(0, parameters.Count).Where(index => !this._aliases.ContainsKey(parameters[index])).ToList();
      var of = copied.Where(index => this.Resolved(edge.Arguments[index]) == value).ToList();
      if (of.Count != 1)
        return false;

      var others = copied.Where(index => index != of[0]).ToList();
      if (others.Any(index => this.Source.KindOf(this.Resolved(edge.Arguments[index])) != DirValueKind.Constant))
        return false;

      var written = others.Select(index => parameters[index]).ToHashSet();
      var block = this.Source.BlockOf(value);
      var (seen, pending) = (new HashSet<DirValue>(), new Stack<DirValue>([value]));
      while (pending.Count > 0) {
        var read = pending.Pop();
        if (written.Contains(read))
          return false;
        if (seen.Add(read) && this.Source.KindOf(read) == DirValueKind.Instruction && this.Source.BlockOf(read) == block)
          foreach (var argument in this.Source.InstructionOf(read).Arguments)
            pending.Push(this.Resolved(argument));
      }

      return true;
    }

    /// <summary>A value as read: resolved, and an alias as the argument it stands for.</summary>
    private DirValue Resolved(DirValue value) {
      value = this.Source.Resolve(value);
      while (this._aliases.TryGetValue(value, out var argument))
        value = this.Source.Resolve(argument);
      return value;
    }

    protected IrExpr Read(DirValue value) {
      value = this.Resolved(value);
      if (this._tables.TryGetValue(value, out var table))
        return new IrConstRef(table);
      if (this._inline.Contains(value))
        return this.Expression(this.Source.InstructionOf(value)) with { Origins = this.Source.OriginsOf(value) };

      return this.Source.KindOf(value) == DirValueKind.Constant
        ? new IrConst(this.Source.TypeOf(value), this.Source.ConstantBits(value))
        : new IrLocalRef(this.LocalOf(value));
    }

    /// <summary>The statements of a block's instructions, each with the origins of its value.</summary>
    protected IEnumerable<IrStmt> Instructions(DirBlock block) {
      foreach (var value in this.Emitted(block).Where(value => !this._inline.Contains(value))) {
        var instruction = this.Source.InstructionOf(value);
        IrStmt statement;
        if (this._cells.Contains(value)) {
          // The local is declared with zero at the top: made once with zero, in the entry block, it needs nothing more.
          if (block == this.Source.Entry && this.Read(instruction.Arguments[0]) is IrConst { Value: 0 })
            continue;

          statement = new IrAssign(this.LocalOf(value), this.Read(instruction.Arguments[0]));
        } else if (this.CellOf(instruction) is { } cell) {
          if (instruction.Operation is DirLoadElement && this._unused.Contains(value))
            continue;

          statement = instruction.Operation is DirStoreElement ? new IrAssign(cell, this.Read(instruction.Arguments[2]))
            : instruction.Type == IrType.Void || this._unused.Contains(value) ? new IrExprStmt(this.Expression(instruction))
            : new IrAssign(this.LocalOf(value), this.Expression(instruction));
        } else {
          statement = instruction.Operation switch {
            DirStoreElement => new IrStore(this.Read(instruction.Arguments[0]), this.Read(instruction.Arguments[1]), this.Read(instruction.Arguments[2])),
            _ when instruction.Type == IrType.Void || this._unused.Contains(value) => new IrExprStmt(this.Expression(instruction)),
            _ => new IrAssign(this.LocalOf(value), this.Expression(instruction))
          };
        }

        yield return statement with { Origins = this.Source.OriginsOf(value) };
      }
    }

    /// <summary>The local of the cell an instruction reads, writes or pins, if it is one of a cell.</summary>
    private IrLocal? CellOf(DirInstruction instruction)
      => instruction.Operation is DirLoadElement or DirStoreElement or DirIntrinsic { Op: IrIntrinsicOp.Pin }
        && instruction.Arguments is [var region, ..] && this._cells.Contains(region = this.Resolved(region)) ? this.LocalOf(region) : null;

    /// <summary>An instruction as an expression: of a cell, the local or its address.</summary>
    private IrExpr Expression(DirInstruction instruction) {
      if (this.CellOf(instruction) is { } cell)
        return instruction.Operation is DirLoadElement ? new IrLocalRef(cell) : new IrIntrinsic(IrIntrinsicOp.AddressOf, instruction.Type, [new IrLocalRef(cell)]);

      return Expression(instruction.Operation, instruction.Type, [.. instruction.Arguments.Select(this.Read)]);
    }

    private static IrExpr Expression(DirOperation operation, IrType type, IrExpr[] arguments) => operation switch {
      DirBinary binary => new IrBinary(binary.Op, arguments[0], arguments[1]),
      DirUnary unary => new IrUnary(unary.Op, arguments[0]),
      DirConvert conversion => new IrConvert(type, arguments[0], conversion.Mode),
      DirIntrinsic intrinsic => new IrIntrinsic(intrinsic.Op, type, arguments),
      DirCall call => new IrCall(call.Callee, type, arguments),
      DirLoadElement => new IrArrayLoad(arguments[0], arguments[1]),
      DirArrayLength => new IrArrayLength(arguments[0]),
      DirNewArray => new IrNewArray(type, arguments[0]),
      _ => new IrHost(((DirHost)operation).Op, type, arguments)
    };

    /// <summary>
    /// The copies of an edge's arguments into its target's parameters, as if all at once: a copy runs once
    /// no other pending copy still reads its target; a cycle of copies goes through a temporary.
    /// </summary>
    protected IEnumerable<IrStmt> Copies(DirEdge edge) {
      var parameters = this.Source.ParametersOf(edge.Target);
      var pending = new List<(IrLocal Target, IrExpr Source)>();
      for (var index = 0; index < parameters.Count; ++index) {
        if (this._aliases.ContainsKey(parameters[index]))
          continue;

        var target = this.LocalOf(parameters[index]);
        var source = this.Read(edge.Arguments[index]);
        if (source is not IrLocalRef { Local: var read } || read != target)
          pending.Add((target, source));
      }

      var copies = new List<IrStmt>();
      while (pending.Count > 0) {
        // Pending copies in the order of their targets' names, which does not depend on the order of the parameters.
        pending.Sort((left, right) => string.CompareOrdinal(left.Target.Name, right.Target.Name));
        var ready = pending.FindIndex(copy => !pending.Any(other => other.Source is IrLocalRef { Local: var read } && read == copy.Target));
        if (ready >= 0) {
          copies.Add(new IrAssign(pending[ready].Target, pending[ready].Source));
          pending.RemoveAt(ready);
          continue;
        }

        // Every pending copy overwrites a local another one reads: a cycle. Save one target, and read the saved value instead.
        var (saved, _) = pending[0];
        var temporary = this.NewLocal(saved.Name + "_saved", saved.Type);
        copies.Add(new IrAssign(temporary, new IrLocalRef(saved)));
        for (var index = 0; index < pending.Count; ++index)
          if (pending[index].Source is IrLocalRef { Local: var read } && read == saved)
            pending[index] = (pending[index].Target, new IrLocalRef(temporary));
      }

      return copies;
    }

    protected IrStmt Return(DirReturn ending) => new IrReturn(ending.Value is { } value ? this.Read(value) : null);

    /// <summary>The statements of a trap: the tree's operation that traps as <see cref="DirTrap"/> does, the sign of a NaN.</summary>
    protected IEnumerable<IrStmt> Trap() {
      yield return new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(double.NaN))]));
      if (this.Source.ReturnType == IrType.Void)
        yield return new IrReturn(null);
      else if (Zero(this.Source.ReturnType) is { } zero)
        yield return new IrReturn(zero);
    }

    protected static IrExpr? Zero(IrType type) => type == IrType.Bool || type.IsInteger || type.IsFloat ? new IrConst(type, 0) : null;

    /// <summary>The function, its locals declared first.</summary>
    protected IrFunction Finish(IEnumerable<IrStmt> body) {
      var statements = body.ToList();
      var declarations = this._declared.OrderBy(local => local.Name, StringComparer.Ordinal).Select(local => (IrStmt)new IrDeclare(local, Zero(local.Type)));
      return new IrFunction(this.Source.Name, true, this.Source.ReturnType, this._parameters, [.. this._declared.OrderBy(local => local.Name, StringComparer.Ordinal)], new IrBlock([.. declarations, .. statements]));
    }

  }

  /// <summary>The structured form of a reducible graph (Ramsey).</summary>
  private sealed class Structurer(DirFunction function, Graph graph, IReadOnlyList<IrModuleConst> constants) : Lowering(function, graph, constants) {

    private enum Kind { Loop, Block, Switch }

    /// <summary>A construct of the tree being built: a loop headed by a block, a block followed by one, or a switch.</summary>
    private sealed class Construct(Kind kind, DirBlock? block) {

      public Kind Kind { get; } = kind;

      public DirBlock? Block { get; } = block;

      /// <summary>Whether the construct ends the body of the construct around it, so that leaving it leaves that one too, past its checks of the exit local, which are false then.</summary>
      public bool Tail { get; init; }

      /// <summary>The exits taken past this construct: the value of the exit local, and the target taken again after it.</summary>
      public List<(int Id, Construct Target)> Pending { get; } = [];

    }

    private IrLocal? _exit;
    private int _exits;

    private int _depth;

    public IrFunction Build() => this.Finish(this.Tree(this.Source.Entry, []));

    /// <summary>A block's structure and that of the merge blocks following it, taken in turn rather than nested.</summary>
    private List<IrStmt> Tree(DirBlock block, List<Construct> context) {
      var statements = new List<IrStmt>();
      this.Follow(block, context, statements);
      return statements;
    }

    private void Follow(DirBlock? next, List<Construct> context, List<IrStmt> statements) {
      while (next is { } block)
        next = this.Head(block, context, statements);
    }

    /// <summary>Adds a block's structure; returns the merge block that follows it in the same context, if any.</summary>
    private DirBlock? Head(DirBlock block, List<Construct> context, List<IrStmt> statements) {
      this.Deeper();
      try {
        var merges = this.Graph.Children[block].Where(this.Graph.IsMerge).OrderByDescending(child => this.Graph.Number[child]).ToList();
        if (!this.Graph.Headers.Contains(block))
          return this.Within(block, merges, context, statements);

        // The merge blocks a loop exits to follow the loop, the merge blocks within it are inside it.
        var members = this.Graph.LoopOf(block);
        return this.Around(block, [.. merges.Where(merge => !members.Contains(merge))], [.. merges.Where(members.Contains)], context, statements);
      } finally {
        --this._depth;
      }
    }

    /// <summary>Adds a loop inside the blocks the merge blocks it exits to follow, the latest outermost; returns the earliest of them.</summary>
    private DirBlock? Around(DirBlock header, List<DirBlock> outside, List<DirBlock> inside, List<Construct> context, List<IrStmt> statements, bool wrapped = false) {
      if (outside.Count == 0) {
        // Wrapped, the loop is all the block around it holds before the merge block that follows.
        var loop = new Construct(Kind.Loop, header) { Tail = wrapped };
        List<Construct> within = [loop, .. context];
        var body = new List<IrStmt>();
        this.Follow(this.Within(header, inside, within, body), within, body);
        statements.AddRange(this.Closed(loop, new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(body)), context, last: true));
        return null;
      }

      var follower = new Construct(Kind.Block, outside[0]);
      List<Construct> around = [follower, .. context];
      var inner = new List<IrStmt>();
      this.Deeper();
      try {
        this.Follow(this.Around(header, outside[1..], inside, around, inner, wrapped: true), around, inner);
      } finally {
        --this._depth;
      }

      statements.AddRange(this.Closed(follower, new IrDoWhile(new IrBlock(inner), new IrConst(IrType.Bool, 0)), context));
      return outside[0];
    }

    /// <summary>Adds a block inside the blocks its merge children follow, the latest outermost; returns the earliest.</summary>
    private DirBlock? Within(DirBlock block, List<DirBlock> merges, List<Construct> context, List<IrStmt> statements) {
      if (merges.Count == 0) {
        statements.AddRange(this.Instructions(block));
        statements.AddRange(this.Terminator(block, context));
        return null;
      }

      var follower = new Construct(Kind.Block, merges[0]);
      List<Construct> inside = [follower, .. context];
      var inner = new List<IrStmt>();
      this.Deeper();
      try {
        this.Follow(this.Within(block, merges[1..], inside, inner), inside, inner);
      } finally {
        --this._depth;
      }

      statements.AddRange(this.Closed(follower, new IrDoWhile(new IrBlock(inner), new IrConst(IrType.Bool, 0)), context));
      return merges[0];
    }

    /// <summary>One level deeper; past <see cref="MaxNesting"/>, or near the end of the stack, the structured form is given up.</summary>
    private void Deeper() {
      if (++this._depth > MaxNesting || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
        throw new TooDeepException();
    }

    /// <summary>A construct, followed by the exits that leave it to go further out.</summary>
    /// <param name="construct">The construct.</param>
    /// <param name="statement">Its statement.</param>
    /// <param name="context">The constructs around it.</param>
    /// <param name="last">Whether nothing follows the construct where it stands but its checks.</param>
    private IReadOnlyList<IrStmt> Closed(Construct construct, IrStmt statement, List<Construct> context, bool last = false) {
      var statements = new List<IrStmt> { statement };
      foreach (var (id, target) in construct.Pending) {
        // Last in a section of a switch that ends the block before the target, the check's end reaches the target.
        var reached = last && context is [{ Kind: Kind.Switch }, var around, ..] && around == target;
        statements.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(this._exit!), new IrConst(IrType.I32, id)),
          new IrBlock([new IrAssign(this._exit!, new IrConst(IrType.I32, 0)), .. reached ? [] : this.Exit(target, context)]), null));
      }

      return statements;
    }

    private IEnumerable<IrStmt> Terminator(DirBlock block, List<Construct> context) {
      switch (this.Source.TerminatorOf(block)) {
        case DirReturn ending:
          return [this.Return(ending)];
        case DirTrap:
          return this.Trap();
        case DirJump jump:
          return this.Branch(block, jump.Target, context);
        case DirBranch branch:
          return [new IrIf(this.Read(branch.Condition), new IrBlock([.. this.Branch(block, branch.Then, context)]), new IrBlock([.. this.Branch(block, branch.Else, context)]))];
        default:
          return this.Switch(block, (DirSwitch)this.Source.TerminatorOf(block)!, context);
      }
    }

    /// <summary>A switch: an if for one case, else a switch whose sections are the edges, labels of one edge together.</summary>
    private IEnumerable<IrStmt> Switch(DirBlock block, DirSwitch choice, List<Construct> context) {
      var value = this.Read(choice.Value);
      if (choice.Cases.Count == 1) {
        var only = choice.Cases[0];
        var test = new IrBinary(IrBinaryOp.Equal, value, new IrConst(this.Source.TypeOf(this.Source.Resolve(choice.Value)), only.Label));
        return [new IrIf(test, new IrBlock([.. this.Branch(block, only.Edge, context)]), new IrBlock([.. this.Branch(block, choice.Default, context)]))];
      }

      var construct = new Construct(Kind.Switch, null);
      var inside = new List<Construct> { construct };
      inside.AddRange(context);
      var sections = choice.Cases.Select(@case => new IrSwitchSection([@case.Label], false, new IrBlock([.. this.Branch(block, @case.Edge, inside)])))
        .Append(new IrSwitchSection([], true, new IrBlock([.. this.Branch(block, choice.Default, inside)])))
        .ToList();
      return this.Closed(construct, new IrSwitch(value, sections), context, last: true);
    }

    /// <summary>An edge: its copies, then a continue of the loop it goes back to, an exit to the merge block it reaches, or its target inline.</summary>
    private IEnumerable<IrStmt> Branch(DirBlock source, DirEdge edge, List<Construct> context) {
      var copies = this.Copies(edge).ToList();
      var target = edge.Target;
      if (this.Graph.Number[target] <= this.Graph.Number[source])
        return [.. copies, .. this.Exit(context.First(construct => construct.Kind == Kind.Loop && construct.Block == target), context)];
      if (this.Graph.IsMerge(target)) {
        // A switch ends the body of the block around it, but for its checks of the exit local, which are false
        // then: the end of a section, where an edge is, reaches the merge block that follows that block.
        var merge = context.First(construct => construct.Kind == Kind.Block && construct.Block == target);
        return context is [{ Kind: Kind.Switch }, var around, ..] && around == merge ? copies : [.. copies, .. this.Exit(merge, context)];
      }

      return [.. copies, .. this.Tree(target, context)];
    }

    /// <summary>
    /// Leaves for a construct: a continue of a loop that is the innermost loop, a break of a block that is the
    /// innermost construct, else an exit through the exit local past the innermost construct, taken again after it.
    /// </summary>
    private IEnumerable<IrStmt> Exit(Construct target, List<Construct> context) {
      if (target.Kind == Kind.Loop && context.First(construct => construct.Kind != Kind.Switch) == target)
        return [new IrContinue()];
      if (target.Kind == Kind.Block && context[0] == target)
        return [new IrBreak()];
      if (target.Kind == Kind.Block && context[0].Tail && context.Count > 1 && context[1] == target)
        return [new IrBreak()];

      this._exit ??= this.NewLocal("exit", IrType.I32);
      var id = ++this._exits;
      context[0].Pending.Add((id, target));
      return [new IrAssign(this._exit, new IrConst(IrType.I32, id)), new IrBreak()];
    }

  }

  /// <summary>The dispatch form: <c>while (true) switch (label)</c>, one section per block.</summary>
  private sealed class Dispatcher(DirFunction function, Graph graph, IReadOnlyList<IrModuleConst> constants) : Lowering(function, graph, constants) {

    private IrLocal? _label;

    public IrFunction Build() {
      this._label = this.NewLocal("label", IrType.I32);
      var sections = this.Graph.Order.Select(block => new IrSwitchSection([this.Graph.Number[block]], false, new IrBlock([.. this.Instructions(block), .. this.Terminator(block)]))).ToList();
      var dispatch = new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([new IrSwitch(new IrLocalRef(this._label), sections)]));
      // Only a section's return or trap leaves the loop: nothing follows it, as nothing follows an endless loop of
      // the structured form, and a compiler that reports code it cannot reach finds none.
      return this.Finish([dispatch]);
    }

    private IEnumerable<IrStmt> Terminator(DirBlock block) {
      switch (this.Source.TerminatorOf(block)) {
        case DirReturn ending:
          return [this.Return(ending)];
        case DirTrap:
          return this.Trap();
        case DirJump jump:
          return this.Go(jump.Target);
        case DirBranch branch:
          return [new IrIf(this.Read(branch.Condition), new IrBlock([.. this.Go(branch.Then)]), new IrBlock([.. this.Go(branch.Else)]))];
        default:
          var choice = (DirSwitch)this.Source.TerminatorOf(block)!;
          var sections = choice.Cases.Select(@case => new IrSwitchSection([@case.Label], false, new IrBlock([.. this.Go(@case.Edge)])))
            .Append(new IrSwitchSection([], true, new IrBlock([.. this.Go(choice.Default)])));
          // A continue inside the inner switch goes to the dispatch loop, as the tree passes it outward.
          return [new IrSwitch(this.Read(choice.Value), [.. sections])];
      }
    }

    private IEnumerable<IrStmt> Go(DirEdge edge)
      => [.. this.Copies(edge), new IrAssign(this._label!, new IrConst(IrType.I32, this.Graph.Number[edge.Target])), new IrContinue()];

  }

}
