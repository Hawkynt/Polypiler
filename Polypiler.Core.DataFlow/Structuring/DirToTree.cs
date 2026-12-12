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
  /// <returns>The function in the tree.</returns>
  /// <exception cref="ArgumentException">A reachable block has no terminator, or ends in an indirect jump, which only recovery resolves.</exception>
  public static IrFunction Structure(DirFunction function, ICollection<Diagnostic>? diagnostics = null) {
    ArgumentNullException.ThrowIfNull(function);
    var graph = new Graph(function);
    if (!graph.IsReducible)
      return Dispatched(function, graph, "an irreducible loop", diagnostics);

    IrFunction structured;
    try {
      structured = new Structurer(function, graph).Build();
    } catch (TooDeepException) {
      return Dispatched(function, graph, $"constructs nested deeper than {MaxNesting}", diagnostics);
    }

    var budget = UnitsPerInstruction * (long)graph.Instructions + BaseUnits;
    var size = Size(structured);
    return size > budget
      ? Dispatched(function, graph, $"{size} units over the size budget of {budget}", diagnostics)
      : structured;
  }

  private static IrFunction Dispatched(DirFunction function, Graph graph, string reason, ICollection<Diagnostic>? diagnostics) {
    diagnostics?.Add(DataFlowDiagnostics.DispatchedFor(function.Name, reason));
    return new Dispatcher(function, graph).Build();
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
      var predecessors = this.Order.ToDictionary(block => block, _ => new List<DirBlock>());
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
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly List<IrLocal> _declared = [];
    private readonly List<IrLocal> _parameters = [];

    protected Lowering(DirFunction function, Graph graph) {
      this.Source = function;
      this.Graph = graph;
      foreach (var parameter in function.Parameters)
        this._parameters.Add(this.LocalOf(parameter, declare: false));
    }

    protected DirFunction Source { get; }

    protected Graph Graph { get; }

    /// <summary>A local of the function, declared at its top with the zero of its type where it has one.</summary>
    protected IrLocal NewLocal(string name, IrType type) {
      var unique = name;
      for (var count = 1; !this._names.Add(unique); ++count)
        unique = $"{name}_{count}";

      var local = new IrLocal(unique, type);
      this._declared.Add(local);
      return local;
    }

    private IrLocal LocalOf(DirValue value, bool declare = true) {
      if (this._locals.TryGetValue(value, out var known))
        return known;

      var name = this.Source.NameOf(value) ?? "v" + value.Index;
      IrLocal local;
      if (declare)
        local = this.NewLocal(name, this.Source.TypeOf(value));
      else {
        this._names.Add(name);
        local = new IrLocal(name, this.Source.TypeOf(value));
      }

      this._locals[value] = local;
      return local;
    }

    protected IrExpr Read(DirValue value) {
      value = this.Source.Resolve(value);
      return this.Source.KindOf(value) == DirValueKind.Constant
        ? new IrConst(this.Source.TypeOf(value), this.Source.ConstantBits(value))
        : new IrLocalRef(this.LocalOf(value));
    }

    /// <summary>The statements of a block's instructions, each with the origins of its value.</summary>
    protected IEnumerable<IrStmt> Instructions(DirBlock block) {
      foreach (var value in this.Source.InstructionsOf(block)) {
        var instruction = this.Source.InstructionOf(value);
        var arguments = instruction.Arguments.Select(this.Read).ToArray();
        IrStmt statement = instruction.Operation switch {
          DirStoreElement => new IrStore(arguments[0], arguments[1], arguments[2]),
          var operation when instruction.Type == IrType.Void => new IrExprStmt(Expression(operation, instruction.Type, arguments)),
          var operation => new IrAssign(this.LocalOf(value), Expression(operation, instruction.Type, arguments))
        };
        yield return statement with { Origins = this.Source.OriginsOf(value) };
      }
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
        var target = this.LocalOf(parameters[index]);
        var source = this.Read(edge.Arguments[index]);
        if (source is not IrLocalRef { Local: var read } || read != target)
          pending.Add((target, source));
      }

      var copies = new List<IrStmt>();
      while (pending.Count > 0) {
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
      var declarations = this._declared.Select(local => (IrStmt)new IrDeclare(local, Zero(local.Type)));
      return new IrFunction(this.Source.Name, true, this.Source.ReturnType, this._parameters, [.. this._declared], new IrBlock([.. declarations, .. statements]));
    }

  }

  /// <summary>The structured form of a reducible graph (Ramsey).</summary>
  private sealed class Structurer(DirFunction function, Graph graph) : Lowering(function, graph) {

    private enum Kind { Loop, Block, Switch }

    /// <summary>A construct of the tree being built: a loop headed by a block, a block followed by one, or a switch.</summary>
    private sealed class Construct(Kind kind, DirBlock? block) {

      public Kind Kind { get; } = kind;

      public DirBlock? Block { get; } = block;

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

        var loop = new Construct(Kind.Loop, block);
        List<Construct> inside = [loop, .. context];
        var body = new List<IrStmt>();
        this.Follow(this.Within(block, merges, inside, body), inside, body);
        statements.AddRange(this.Closed(loop, new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(body)), context));
        return null;
      } finally {
        --this._depth;
      }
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
    private IReadOnlyList<IrStmt> Closed(Construct construct, IrStmt statement, List<Construct> context) {
      var statements = new List<IrStmt> { statement };
      foreach (var (id, target) in construct.Pending)
        statements.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(this._exit!), new IrConst(IrType.I32, id)),
          new IrBlock([new IrAssign(this._exit!, new IrConst(IrType.I32, 0)), .. this.Exit(target, context)]), null));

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
      return this.Closed(construct, new IrSwitch(value, sections), context);
    }

    /// <summary>An edge: its copies, then a continue of the loop it goes back to, an exit to the merge block it reaches, or its target inline.</summary>
    private IEnumerable<IrStmt> Branch(DirBlock source, DirEdge edge, List<Construct> context) {
      var copies = this.Copies(edge).ToList();
      var target = edge.Target;
      if (this.Graph.Number[target] <= this.Graph.Number[source])
        return [.. copies, .. this.Exit(context.First(construct => construct.Kind == Kind.Loop && construct.Block == target), context)];
      if (this.Graph.IsMerge(target))
        return [.. copies, .. this.Exit(context.First(construct => construct.Kind == Kind.Block && construct.Block == target), context)];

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

      this._exit ??= this.NewLocal("exit", IrType.I32);
      var id = ++this._exits;
      context[0].Pending.Add((id, target));
      return [new IrAssign(this._exit, new IrConst(IrType.I32, id)), new IrBreak()];
    }

  }

  /// <summary>The dispatch form: <c>while (true) switch (label)</c>, one section per block.</summary>
  private sealed class Dispatcher(DirFunction function, Graph graph) : Lowering(function, graph) {

    private IrLocal? _label;

    public IrFunction Build() {
      this._label = this.NewLocal("label", IrType.I32);
      var sections = this.Graph.Order.Select(block => new IrSwitchSection([this.Graph.Number[block]], false, new IrBlock([.. this.Instructions(block), .. this.Terminator(block)]))).ToList();
      var dispatch = new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([new IrSwitch(new IrLocalRef(this._label), sections)]));
      return this.Finish([dispatch, .. this.Trap()]);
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
