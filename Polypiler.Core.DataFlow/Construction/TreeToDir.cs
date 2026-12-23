using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// Converts functions of the tree into DIR by SSA construction: Braun, Buchwald, Hack, Leißa, Mallon and
/// Zwinkau, "Simple and Efficient Construction of SSA Form" (CC 2013), with block parameters in place of
/// phis (ADR 0100).
/// <para>
/// Structured statements become blocks and terminators. A local the function reads and writes becomes SSA
/// values: a block whose predecessors are not all known yet (an unsealed loop header) gets a parameter
/// for each local read in it, whose arguments arrive on the incoming edges when the block is sealed; a
/// parameter whose arguments are all one value is replaced by that value and removed. A local whose
/// address is taken stays memory: a region of one element made where it is declared, read and written by
/// element, its address the address of that element. Evaluation order, traps and effects are the tree's:
/// every operation is the tree's own, in the order the tree evaluates them. Every instruction keeps the
/// origins of the expression it came from, or of its statement when the expression has none.
/// </para>
/// <para>
/// A function that uses a construct DIR has no operation for stays a tree, with <c>PLY4107</c>; it is never
/// converted in part.
/// </para>
/// </summary>
public static class TreeToDir {

  /// <summary>Converts a function.</summary>
  /// <param name="module">The module of the function: its functions are what calls may name, its constants what the function may read.</param>
  /// <param name="function">The function, which <see cref="IrVerifier"/> accepts.</param>
  /// <param name="diagnostics">Receives <c>PLY4107</c> for a function that stays a tree.</param>
  /// <returns>The function in DIR, or <see langword="null"/> when it stays a tree.</returns>
  public static DirFunction? Convert(IrModule module, IrFunction function, ICollection<Diagnostic> diagnostics) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(diagnostics);
    try {
      // A test of a local after an inner loop, whose value reaches it through a loop header, is decided
      // per edge only once the header is sealed - and a flag the tests reset is one constant at the header
      // only once they are decided. The first conversion finds, for each flag (a local only ever given
      // constants), the constant it enters each loop with; the next reads the flag so at the header,
      // decides the tests on their edges and checks every edge into the header for that constant. A flag
      // an edge contradicts is read as a parameter in the next try; with none left, the first stands.
      var first = new Builder(module, function, null);
      var converted = first.Run();
      if (!first.Undecided)
        return converted;

      for (var guesses = first.Guesses(); guesses.Count > 0;) {
        try {
          return new Builder(module, function, guesses).Run();
        } catch (KnownMismatchException mismatch) {
          guesses.Remove(mismatch.Key);
        }
      }

      return converted;
    } catch (NoDirFormException refusal) {
      diagnostics.Add(DataFlowDiagnostics.StaysTreeFor(function.Name, refusal.Construct));
      return null;
    }
  }

  /// <summary>
  /// Converts the functions of a module: every one that converts and whose calls all name functions that
  /// convert too, so that the module runs without the tree. The signature of an abstract method has no code
  /// to convert and is left out without a diagnostic.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="diagnostics">Receives <c>PLY4107</c> for each function that stays a tree.</param>
  /// <returns>The module of the functions in DIR, in the order of the tree.</returns>
  public static DirModule Convert(IrModule module, ICollection<Diagnostic> diagnostics) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(diagnostics);
    var converted = new Dictionary<string, DirFunction>(StringComparer.Ordinal);
    foreach (var function in module.Functions.Where(function => !IsSignature(function)))
      if (Convert(module, function, diagnostics) is { } dir)
        converted[function.Name] = dir;

    // A function that calls one which stays a tree stays a tree too, until no call is left unresolved.
    for (var changed = true; changed;) {
      changed = false;
      foreach (var (name, function) in converted.ToList()) {
        var missing = function.Blocks.SelectMany(function.InstructionsOf).Select(value => function.InstructionOf(value).Operation)
          .OfType<DirCall>().FirstOrDefault(call => !converted.ContainsKey(call.Callee));
        if (missing is null)
          continue;

        converted.Remove(name);
        diagnostics.Add(DataFlowDiagnostics.StaysTreeFor(name, $"a call of '{missing.Callee}', which stays a tree,"));
        changed = true;
      }
    }

    return new DirModule(module.Name, module.Functions.Where(function => converted.ContainsKey(function.Name)).Select(function => converted[function.Name]));
  }

  /// <summary>
  /// Whether a function is the signature of an abstract method of its receiver's class or interface: no
  /// code, only the shape of its implementations, which nothing calls and which stays as it is.
  /// </summary>
  /// <param name="function">The function.</param>
  /// <returns><see langword="true"/> for the signature of an abstract method.</returns>
  public static bool IsSignature(IrFunction function)
    => function.Parameters is [{ Type: var receiver }, ..]
      && (receiver.ClassType?.Methods ?? receiver.InterfaceType?.Methods ?? [])
        .Any(method => method.Dispatch == IrDispatch.Abstract && method.Function == function.Name);

  /// <summary>The name of a node of the tree as <c>PLY4107</c> reports it: <c>IrStrConst</c> is <c>str const</c>, <c>IrAwait</c> is <c>await</c>.</summary>
  /// <param name="node">The node.</param>
  /// <returns>The name.</returns>
  internal static string Describe(object node) {
    var name = node.GetType().Name;
    if (name.StartsWith("Ir", StringComparison.Ordinal))
      name = name[2..];

    var words = new StringBuilder();
    foreach (var character in name) {
      if (char.IsUpper(character) && words.Length > 0)
        words.Append(' ');
      words.Append(char.ToLowerInvariant(character));
    }

    return words.ToString();
  }

  /// <summary>
  /// A name without its numbering suffixes <c>_n</c>, which the parameters of one local get and a local of
  /// structured DIR keeps: numbered afresh, a function converted again from its own structured form gets
  /// the names it had.
  /// </summary>
  internal static string Stem(string name) {
    while (true) {
      var underscore = name.LastIndexOf('_');
      if (underscore <= 0 || underscore == name.Length - 1 || !name[(underscore + 1)..].All(char.IsAsciiDigit))
        return name;

      name = name[..underscore];
    }
  }

  /// <summary>A construct with no DIR form, which leaves the function a tree.</summary>
  private sealed class NoDirFormException(string construct) : Exception(construct) {

    public string Construct { get; } = construct;

  }

  /// <summary>A local read as a constant at a loop header, which an edge into the header contradicts.</summary>
  private sealed class KnownMismatchException((IrStmt Loop, IrLocal Local) key) : Exception {

    public (IrStmt Loop, IrLocal Local) Key { get; } = key;

  }

  private sealed class Builder {

    private readonly IrModule _module;
    private readonly IrFunction _tree;
    private readonly DirFunction _function;
    private readonly HashSet<IrLocal> _memory;
    private readonly HashSet<string> _callable;
    private readonly Dictionary<(IrLocal Local, DirBlock Block), DirValue> _definitions = [];
    private readonly HashSet<DirBlock> _sealed = [];
    private readonly HashSet<DirBlock> _unreachable = [];
    private readonly HashSet<DirBlock> _written = [];
    private readonly Dictionary<DirBlock, List<(IrLocal Local, DirValue Parameter)>> _incomplete = [];
    private readonly Stack<(DirBlock Break, DirBlock? Continue)> _targets = new();
    private readonly Dictionary<IrModuleConst, DirValue> _tables = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
    private IReadOnlyList<Origin> _statement = [];
    private readonly IReadOnlyDictionary<(IrStmt Loop, IrLocal Local), long>? _known;
    private readonly Dictionary<DirBlock, IrStmt> _loops = [];
    private readonly List<(IrStmt Loop, DirBlock Header, IrLocal Local, DirValue Parameter)> _headerParameters = [];
    private readonly HashSet<IrLocal> _flags;
    private readonly List<(IrStmt Loop, DirBlock Header, IrLocal Local, long Bits)> _expected = [];

    /// <summary>Whether a test of a local was left undecided because a value reaching it was not yet a constant.</summary>
    public bool Undecided { get; private set; }

    /// <summary>For each flag and loop, the constant the flag enters the loop with, by its parameter at the header.</summary>
    public Dictionary<(IrStmt Loop, IrLocal Local), long> Guesses() {
      var guesses = new Dictionary<(IrStmt Loop, IrLocal Local), long>();
      foreach (var (loop, header, local, parameter) in this._headerParameters.Where(entry => this._flags.Contains(entry.Local))) {
        var value = this._function.Resolve(parameter);
        if (this._function.KindOf(value) == DirValueKind.Constant) {
          guesses[(loop, local)] = this._function.ConstantBits(value);
          continue;
        }

        if (this._function.KindOf(value) != DirValueKind.Parameter || !this._function.ParametersOf(header).Contains(value))
          continue;

        var index = IndexOf(this._function.ParametersOf(header), value);
        foreach (var (block, edge) in this._function.Predecessors(header))
          if (this._function.Resolve(this._function.TerminatorOf(block)!.Edges[edge].Arguments[index]) is var argument && this._function.KindOf(argument) == DirValueKind.Constant) {
            guesses[(loop, local)] = this._function.ConstantBits(argument);
            break;
          }
      }

      return guesses;
    }

    private DirBlock _current;

    public Builder(IrModule module, IrFunction function, IReadOnlyDictionary<(IrStmt Loop, IrLocal Local), long>? known) {
      this._known = known;
      this._module = module;
      this._tree = function;
      this._function = new DirFunction(function.Name, function.ReturnType, "entry");
      this._names["entry"] = 1;
      this._callable = new HashSet<string>(module.Functions.Select(candidate => candidate.Name), StringComparer.Ordinal);
      this._memory = [.. IrTree.Nodes(function.Body).OfType<IrIntrinsic>()
        .Where(intrinsic => intrinsic.Op == IrIntrinsicOp.AddressOf && intrinsic.Arguments is [IrLocalRef])
        .Select(intrinsic => ((IrLocalRef)intrinsic.Arguments[0]).Local)];

      // A flag: a local of the function's own that every assignment and its declaration give a constant.
      var statements = new List<IrStmt>();
      var pending = new Stack<IrStmt>([function.Body]);
      while (pending.Count > 0) {
        var statement = pending.Pop();
        statements.Add(statement);
        foreach (var inner in statement is IrBlock block ? block.Statements : IrTree.Blocks(statement))
          pending.Push(inner);
      }

      var stepped = IrTree.Nodes(function.Body).OfType<IrStep>().Select(step => step.Target).OfType<IrLocalRef>().Select(reference => reference.Local).ToHashSet();
      this._flags = [.. function.Locals.Where(local => !this._memory.Contains(local) && !stepped.Contains(local) && IsConstant(local.Type)
        && statements.All(statement => statement switch {
          IrAssign assign when assign.Local == local => assign.Value is IrConst,
          IrDeclare declare when declare.Local == local => declare.Initializer is null or IrConst,
          _ => true
        }))];
    }

    public DirFunction Run() {
      var entry = this._function.Entry;
      this._sealed.Add(entry);
      this._current = entry;
      foreach (var parameter in this._tree.Parameters) {
        var value = this._function.AddParameter(entry, parameter.Type, this.Unique(parameter.Name));
        this.Define(parameter, value, []);
      }

      this.Statements(this._tree.Body);
      if (this._function.TerminatorOf(this._current) is null)
        this.Terminate(this._tree.ReturnType == IrType.Void ? new DirReturn(null) : DirTrap.Instance);

      return this._function;
    }

    // --- blocks and edges ---

    private DirBlock Block(string kind) => this._function.AddBlock(this.Unique(kind));

    /// <summary>A name the text form can write and no other block or value of the function has.</summary>
    private string Unique(string name) {
      var valid = name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
        && !DirSyntax.Keywords.Contains(name) && !DirSyntax.Operations.ContainsKey(name);
      var stem = valid ? name : "_" + string.Concat(name.Where(char.IsAsciiLetterOrDigit));
      var count = this._names.GetValueOrDefault(stem);
      this._names[stem] = count + 1;
      if (count == 0)
        return stem;

      string candidate;
      do
        candidate = stem + "_" + count++;
      while (!this._names.TryAdd(candidate, 1));
      this._names[stem] = count;
      return candidate;
    }

    /// <summary>Ends the current block; a block no edge reaches ends in a trap, so that no edge leaves it into code that runs.</summary>
    private void Terminate(DirTerminator terminator)
      => this._function.SetTerminator(this._current, this._unreachable.Contains(this._current) ? DirTrap.Instance : Folded(terminator));

    /// <summary>A branch on a constant is a jump to the edge it takes: the other target is reached by no edge from here.</summary>
    private DirTerminator Folded(DirTerminator terminator)
      => terminator is DirBranch branch && this._function.KindOf(this._function.Resolve(branch.Condition)) == DirValueKind.Constant
        ? new DirJump(this._function.ConstantBits(this._function.Resolve(branch.Condition)) != 0 ? branch.Then : branch.Else)
        : terminator;

    private void Jump(DirBlock target, params DirValue[] arguments) => this.Terminate(new DirJump(new DirEdge(target, arguments)));

    /// <summary>Continues in a block no edge reaches: the code after a return, a break or a continue.</summary>
    private void Dead() {
      this._current = this.Block("dead");
      this._sealed.Add(this._current);
      this._unreachable.Add(this._current);
    }

    private void AddArgument(DirPredecessor predecessor, DirValue argument) {
      var terminator = this._function.TerminatorOf(predecessor.Block)!;
      var edges = terminator.Edges.ToArray();
      edges[predecessor.Edge] = new DirEdge(edges[predecessor.Edge].Target, [.. edges[predecessor.Edge].Arguments, argument]);
      this._function.SetTerminator(predecessor.Block, terminator.WithEdges(edges));
    }

    // --- Braun et al. ---

    private void Write(IrLocal local, DirValue value) {
      this._definitions[(local, this._current)] = value;
      this._written.Add(this._current);
    }

    private DirValue Read(IrLocal local, DirBlock block)
      => this._definitions.TryGetValue((local, block), out var value) ? this._function.Resolve(value) : this.ReadRecursive(local, block);

    private DirValue ReadRecursive(IrLocal local, DirBlock block) {
      var predecessors = this._function.Predecessors(block);
      DirValue value;
      if (!this._sealed.Contains(block) && this._loops.TryGetValue(block, out var loop) && this._known?.TryGetValue((loop, local), out var bits) == true) {
        value = this._function.Constant(local.Type, bits);
        this._expected.Add((loop, block, local, bits));
      } else if (!this._sealed.Contains(block)) {
        value = this._function.AddParameter(block, local.Type, this.Unique(TreeToDir.Stem(local.Name)));
        if (!this._incomplete.TryGetValue(block, out var pending))
          this._incomplete[block] = pending = [];
        pending.Add((local, value));
        if (this._loops.TryGetValue(block, out var header) && IsConstant(local.Type))
          this._headerParameters.Add((header, block, local, value));
      } else if (predecessors.Count == 1) {
        value = this.Read(local, predecessors[0].Block);
      } else if (predecessors.Count == 0) {
        // No definition reaches: only code no edge reaches, which reads what it likes, as the tree never runs it.
        value = this.Zero(local.Type) ?? throw new NoDirFormException($"a read of '{local.Name}' where it may hold no value");
      } else {
        value = this._function.AddParameter(block, local.Type, this.Unique(TreeToDir.Stem(local.Name)));
        this._definitions[(local, block)] = value;
        foreach (var predecessor in predecessors)
          this.AddArgument(predecessor, this.Read(local, predecessor.Block));
        value = this.RemoveTrivial(block, value);
      }

      this._definitions[(local, block)] = value;
      return value;
    }

    /// <summary>Replaces a parameter whose arguments are all one value (or the parameter itself) by that value.</summary>
    private DirValue RemoveTrivial(DirBlock block, DirValue parameter) {
      var index = IndexOf(this._function.ParametersOf(block), parameter);
      DirValue? same = null;
      foreach (var (predecessor, edge) in this._function.Predecessors(block)) {
        var argument = this._function.Resolve(this._function.TerminatorOf(predecessor)!.Edges[edge].Arguments[index]);
        if (argument == same || argument == parameter)
          continue;
        if (same is not null)
          return parameter;
        same = argument;
      }

      // A parameter only its own block passes is a value no definition reaches; it stays, as a value of code that never runs.
      if (same is not { } replacement || this._function.TypeOf(replacement) != this._function.TypeOf(parameter))
        return parameter;

      this._function.ReplaceUses(parameter, replacement);
      this._function.RemoveParameter(block, index);
      return replacement;
    }

    /// <summary>Whether a value of a type can be a constant of the function (<see cref="DirFunction.Constant"/>).</summary>
    private static bool IsConstant(IrType type) => type == IrType.Bool || type.IsInteger || type.IsFloat;

    private static int IndexOf(IReadOnlyList<DirValue> values, DirValue value) {
      for (var index = 0; ; ++index)
        if (values[index] == value)
          return index;
    }

    private void Seal(DirBlock block) {
      foreach (var (loop, _, local, bits) in this._expected.Where(expected => expected.Header == block).ToList())
        foreach (var predecessor in this._function.Predecessors(block))
          if (this.Read(local, predecessor.Block) is var value && (this._function.KindOf(value) != DirValueKind.Constant || !Same(local.Type, this._function.ConstantBits(value), bits)))
            throw new KnownMismatchException((loop, local));

      if (this._incomplete.TryGetValue(block, out var pending)) {
        // By index: a read on a predecessor may come back to this block, which is not sealed yet.
        for (var index = 0; index < pending.Count; ++index)
          foreach (var predecessor in this._function.Predecessors(block))
            this.AddArgument(predecessor, this.Read(pending[index].Local, predecessor.Block));

        this._incomplete.Remove(block);
        this._sealed.Add(block);
        foreach (var (_, parameter) in pending)
          if (this._function.ParametersOf(block).Contains(parameter))
            this.RemoveTrivial(block, parameter);
      }

      this._sealed.Add(block);
    }

    // --- locals ---

    /// <summary>Gives a local its first value: a value, or for a local whose address is taken a region of one element holding it.</summary>
    private void Define(IrLocal local, DirValue value, IReadOnlyList<Origin> origins) {
      if (!this._memory.Contains(local)) {
        this.Write(local, value);
        return;
      }

      var region = this.Append(new DirIntrinsic(IrIntrinsicOp.ArrayOf), IrType.Array(local.Type), [value], origins);
      this.Write(local, region);
    }

    private DirValue Load(IrLocal local, IReadOnlyList<Origin> origins)
      => this._memory.Contains(local)
        ? this.Append(DirLoadElement.Instance, local.Type, [this.Read(local, this._current), this._function.Constant(IrType.I32, 0)], origins)
        : this.Read(local, this._current);

    private void Store(IrLocal local, DirValue value, IReadOnlyList<Origin> origins) {
      if (this._memory.Contains(local))
        this.Append(DirStoreElement.Instance, IrType.Void, [this.Read(local, this._current), this._function.Constant(IrType.I32, 0), value], origins);
      else
        this.Write(local, value);
    }

    private DirValue? Zero(IrType type) => IsConstant(type) ? this._function.Constant(type, 0) : null;

    private DirValue Append(DirOperation operation, IrType type, DirValue[] arguments, IReadOnlyList<Origin> origins) {
      var value = this._function.Append(this._current, operation, type, arguments);
      this._function.SetOrigins(value, origins.Count > 0 ? origins : this._statement);
      return value;
    }

    // --- statements ---

    private void Statements(IrBlock block) {
      foreach (var statement in block.Statements)
        this.Statement(statement);
    }

    private void Statement(IrStmt statement) {
      var outer = this._statement;
      if (statement is not IrBlock && statement.Origins.Count > 0)
        this._statement = statement.Origins;

      try {
        this.Execute(statement);
      } finally {
        this._statement = outer;
      }
    }

    private void Execute(IrStmt statement) {
      switch (statement) {
        case IrBlock block:
          this.Statements(block);
          break;
        case IrDeclare { Initializer: { } initializer } declare:
          this.Define(declare.Local, this.Expression(initializer), declare.Origins);
          break;
        case IrDeclare declare:
          // A declaration without a value keeps what the local held; a region of one element starts at zero.
          if (this._memory.Contains(declare.Local))
            this.Define(declare.Local, this.Zero(declare.Local.Type) ?? throw new NoDirFormException($"a local of type {declare.Local.Type} without a value"), declare.Origins);
          break;
        case IrAssign assign:
          this.Store(assign.Local, this.Expression(assign.Value), assign.Origins);
          break;
        case IrExprStmt evaluated:
          this.Expression(evaluated.Expression);
          break;
        case IrStore store: {
          var array = this.Expression(store.Array);
          var index = this.Expression(store.Index);
          var value = this.Expression(store.Value);
          this.Append(DirStoreElement.Instance, IrType.Void, [array, index, value], store.Origins);
          break;
        }
        case IrIf choice:
          this.If(choice);
          break;
        case IrWhile loop:
          this.While(loop);
          break;
        case IrDoWhile loop:
          this.DoWhile(loop);
          break;
        case IrFor loop:
          this.For(loop);
          break;
        case IrSwitch selection:
          this.Switch(selection);
          break;
        case IrBreak:
          this.Jump(this._targets.Peek().Break);
          this.Dead();
          break;
        case IrContinue:
          this.Jump(this._targets.First(target => target.Continue is not null).Continue!.Value);
          this.Dead();
          break;
        case IrReturn result:
          this.Terminate(new DirReturn(result.Value is { } returned ? this.Expression(returned) : null));
          this.Dead();
          break;
        default:
          throw new NoDirFormException(Describe(statement));
      }
    }

    private void If(IrIf choice) {
      var then = this.Block("then");
      var otherwise = choice.Else is null ? null : (DirBlock?)this.Block("else");
      var join = this.Block("join");
      if (Tested(choice.Condition) is var (local, constant, equal) && this.Arriving(local) is { } arriving)
        this.Thread(arriving, bits => Same(local.Type, bits, constant) == equal ? then : otherwise ?? join);
      else
        this.Terminate(new DirBranch(this.Expression(choice.Condition), new DirEdge(then, []), new DirEdge(otherwise ?? join, [])));
      this.Enter(then);
      this.Statements(choice.Then);
      this.Jump(join);
      if (otherwise is { } elseBlock) {
        this.Enter(elseBlock);
        this.Statements(choice.Else!);
        this.Jump(join);
      }

      this.Enter(join);
    }

    /// <summary>
    /// The constant a local holds on each edge into the current block, where the block has nothing of its
    /// own yet - no instruction, parameter or assignment - and every edge brings a constant: then a test
    /// of the local is decided on each edge, and the edge can go straight where the test sends it. The
    /// structured form tests its exit local so after every construct an exit leaves.
    /// </summary>
    private List<(DirPredecessor Edge, long Bits)>? Arriving(IrLocal local) {
      var block = this._current;
      if (block == this._function.Entry || this._memory.Contains(local) || this._unreachable.Contains(block) || !this._sealed.Contains(block)
          || this._written.Contains(block) || this._function.InstructionsOf(block).Count > 0 || this._function.ParametersOf(block).Count > 0
          || !(local.Type == IrType.Bool || local.Type.IsInteger))
        return null;

      var predecessors = this._function.Predecessors(block);
      var arriving = new List<(DirPredecessor Edge, long Bits)>();
      foreach (var predecessor in predecessors) {
        var value = this.Read(local, predecessor.Block);
        if (this._function.KindOf(value) != DirValueKind.Constant) {
          this.Undecided = true;
          return null;
        }
        arriving.Add((predecessor, this._function.ConstantBits(value)));
      }

      return predecessors.Count > 0 ? arriving : null;
    }

    /// <summary>A comparison of a local with a constant for equality or inequality: the local, the constant and whether it tests equality.</summary>
    private static (IrLocal Local, long Constant, bool Equal)? Tested(IrExpr condition) => condition switch {
      IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: IrLocalRef { Local: var local }, Right: IrConst constant } test => (local, constant.Value, test.Op == IrBinaryOp.Equal),
      IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: IrConst constant, Right: IrLocalRef { Local: var local } } test => (local, constant.Value, test.Op == IrBinaryOp.Equal),
      _ => null
    };

    /// <summary>Sends each edge into the current block to the target its constant decides; the block is left to no edge.</summary>
    private void Thread(List<(DirPredecessor Edge, long Bits)> arriving, Func<long, DirBlock> target) {
      foreach (var ((block, index), bits) in arriving) {
        var terminator = this._function.TerminatorOf(block)!;
        var edges = terminator.Edges.ToArray();
        edges[index] = new DirEdge(target(bits), edges[index].Arguments);
        this._function.SetTerminator(block, terminator.WithEdges(edges));
      }

      this._unreachable.Add(this._current);
      this._function.SetTerminator(this._current, DirTrap.Instance);
    }

    /// <summary>Whether two numbers are one value of an integer or <c>bool</c> type: equal in the bits of its width.</summary>
    private static bool Same(IrType type, long left, long right) {
      var width = type == IrType.Bool ? 1 : type.Bits;
      var mask = width >= 64 ? -1L : (1L << width) - 1;
      return ((left ^ right) & mask) == 0;
    }

    /// <summary>Continues in a block whose predecessors are all known.</summary>
    private void Enter(DirBlock block) {
      this.Seal(block);
      this._current = block;
      // A block whose predecessors are all known and none: the join of two arms that both left, the
      // test of a loop whose body always leaves, the code a constant condition skips.
      if (this._function.Predecessors(block).Count == 0)
        this._unreachable.Add(block);
    }

    private void While(IrWhile loop) {
      var header = this.Block("loop");
      this._loops[header] = loop;
      var exit = this.Block("exit");
      this.Jump(header);
      this._current = header;
      // An endless loop is its body: the header holds it, and only a break reaches the exit.
      if (loop.Condition is not IrConst { Value: not 0 }) {
        var body = this.Block("body");
        this.Terminate(new DirBranch(this.Expression(loop.Condition), new DirEdge(body, []), new DirEdge(exit, [])));
        this.Enter(body);
      }

      this._targets.Push((exit, header));
      this.Statements(loop.Body);
      this._targets.Pop();
      this.Jump(header);
      this.Seal(header);
      this.Enter(exit);
    }

    private void DoWhile(IrDoWhile loop) {
      var body = this.Block("body");
      var test = this.Block("test");
      var exit = this.Block("exit");
      this.Jump(body);
      // A loop whose condition is the constant false runs its body once: no edge comes back, and the body is
      // a block like any other, whose predecessor is known now.
      var once = loop.Condition is IrConst { Value: 0 };
      if (once)
        this.Seal(body);
      else
        this._loops[body] = loop;
      this._current = body;
      this._targets.Push((exit, test));
      this.Statements(loop.Body);
      this._targets.Pop();
      this.Jump(test);
      this.Enter(test);
      if (once) {
        this.Jump(exit);
      } else {
        this.Terminate(new DirBranch(this.Expression(loop.Condition), new DirEdge(body, []), new DirEdge(exit, [])));
        this.Seal(body);
      }

      this.Enter(exit);
    }

    private void For(IrFor loop) {
      var header = this.Block("loop");
      this._loops[header] = loop;
      var body = this.Block("body");
      var step = this.Block("step");
      var exit = this.Block("exit");
      this.Jump(header);
      this._current = header;
      this.Terminate(new DirBranch(this.Expression(loop.Condition), new DirEdge(body, []), new DirEdge(exit, [])));
      this.Enter(body);
      this._targets.Push((exit, step));
      this.Statements(loop.Body);
      this._targets.Pop();
      this.Jump(step);
      this.Enter(step);
      this.Statements(loop.Step);
      this.Jump(header);
      this.Seal(header);
      this.Enter(exit);
    }

    private void Switch(IrSwitch selection) {
      var sections = selection.Sections.Select(_ => this.Block("case")).ToArray();
      var exit = this.Block("exit");
      var cases = new List<DirSwitchCase>();
      var fallback = exit;
      for (var index = 0; index < sections.Length; ++index) {
        cases.AddRange(selection.Sections[index].Labels.Select(label => new DirSwitchCase(label, new DirEdge(sections[index], []))));
        if (selection.Sections[index].IsDefault && fallback == exit)
          fallback = sections[index];
      }

      if (selection.Value is IrLocalRef { Local: var local } && this.Arriving(local) is { } arriving)
        this.Thread(arriving, bits => cases.FirstOrDefault(@case => Same(local.Type, bits, @case.Label))?.Edge.Target ?? fallback);
      else
        this.Terminate(new DirSwitch(this.Expression(selection.Value), cases, new DirEdge(fallback, [])));
      this._targets.Push((exit, null));
      for (var index = 0; index < sections.Length; ++index) {
        this.Enter(sections[index]);
        this.Statements(selection.Sections[index].Body);
        this.Jump(exit);
      }

      this._targets.Pop();
      this.Enter(exit);
    }

    // --- expressions ---

    private DirValue Expression(IrExpr expression) {
      var origins = expression.Origins;
      switch (expression) {
        case IrConst constant:
          return this.Constant(constant.Type, constant.Value);
        case IrConstRef reference:
          return this.Table(reference.Constant);
        case IrLocalRef reference:
          return this.Load(reference.Local, origins);
        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical:
          return this.ShortCircuit(logical);
        case IrBinary binary: {
          var left = this.Expression(binary.Left);
          var right = this.Expression(binary.Right);
          return this.Folded(binary, [left, right]) ?? this.Append(new DirBinary(binary.Op), binary.Type, [left, right], origins);
        }
        case IrUnary unary: {
          var operand = this.Expression(unary.Operand);
          return this.Folded(unary, [operand]) ?? this.Append(new DirUnary(unary.Op), unary.Type, [operand], origins);
        }
        case IrConvert conversion: {
          var operand = this.Expression(conversion.Operand);
          return this.Folded(conversion, [operand]) ?? this.Append(new DirConvert(conversion.Contract), conversion.Type, [operand], origins);
        }
        case IrConditional choice:
          return this.Conditional(choice);
        case IrArrayLoad { Array: IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: var elements }, Index: IrConst { Value: var at } } load
          when at >= 0 && at < elements.Count && elements.All(element => element is IrConst) && IsConstant(load.Type):
          // An element of a fresh array of constants, which nothing else reads or writes, is that constant.
          return this.Constant(load.Type, ((IrConst)elements[(int)at]).Value);
        case IrArrayLoad load: {
          var array = this.Expression(load.Array);
          var index = this.Expression(load.Index);
          return this.Append(DirLoadElement.Instance, load.Type, [array, index], origins);
        }
        case IrArrayLength length:
          return this.Append(DirArrayLength.Instance, length.Type, [this.Expression(length.Array)], origins);
        case IrNewArray creation:
          return this.Append(DirNewArray.Instance, creation.Type, [this.Expression(creation.Length)], origins);
        case IrIntrinsic { Op: IrIntrinsicOp.AddressOf, Arguments: [IrLocalRef target] } address:
          return this.Append(new DirIntrinsic(IrIntrinsicOp.Pin), address.Type, [this.Read(target.Local, this._current)], origins);
        case IrIntrinsic { Op: IrIntrinsicOp.Pin }:
          // A pin holds its region until the end of the block that declares it, an end DIR has no operation for.
          throw new NoDirFormException("a pin");
        case IrIntrinsic { Op: IrIntrinsicOp.StackAlloc, Type.IsPointer: true }:
          throw new NoDirFormException("a stackalloc into a pointer");
        case IrIntrinsic intrinsic:
          return this.Append(new DirIntrinsic(intrinsic.Op), intrinsic.Type, [.. intrinsic.Arguments.Select(this.Expression)], origins);
        case IrCall call when this._callable.Contains(call.Function):
          return this.Append(new DirCall(call.Function), call.Type, [.. call.Arguments.Select(this.Expression)], origins);
        case IrCall call:
          throw new NoDirFormException($"a call of '{call.Function}', which the module does not define,");
        case IrHost operation:
          return this.Append(new DirHost(operation.Op), operation.Type, [.. operation.Arguments.Select(this.Expression)], origins);
        case IrStep { Target: IrLocalRef target } step: {
          var before = this.Load(target.Local, origins);
          var after = this.Stepped(step, before, origins);
          this.Store(target.Local, after, origins);
          return step.Postfix ? before : after;
        }
        case IrStep { Target: IrArrayLoad element } step: {
          var array = this.Expression(element.Array);
          var index = this.Expression(element.Index);
          var before = this.Append(DirLoadElement.Instance, step.Type, [array, index], origins);
          var after = this.Stepped(step, before, origins);
          this.Append(DirStoreElement.Instance, IrType.Void, [array, index, after], origins);
          return step.Postfix ? before : after;
        }
        case IrBlockValue block:
          this.Statements(block.Body);
          return this.Expression(block.Value);
        default:
          throw new NoDirFormException(Describe(expression));
      }
    }

    /// <summary>
    /// An operation on integer or <c>bool</c> constants with an integer or <c>bool</c> result, which the
    /// shared semantics evaluate here, as the interpreter would; <see langword="null"/> for any other, and
    /// for one that traps, which stays an instruction and traps where it runs.
    /// </summary>
    private DirValue? Folded(IrExpr operation, DirValue[] operands) {
      if (!IsWhole(operation.Type) || operands.Any(operand => this._function.KindOf(this._function.Resolve(operand)) != DirValueKind.Constant || !IsWhole(this._function.TypeOf(operand))))
        return null;

      var constants = operands.Select(operand => new IrConst(this._function.TypeOf(operand), this._function.ConstantBits(this._function.Resolve(operand)))).ToArray();
      IrExpr constant = operation switch {
        IrBinary binary => binary with { Left = constants[0], Right = constants[1] },
        IrUnary unary => unary with { Operand = constants[0] },
        _ => ((IrConvert)operation) with { Operand = constants[0] }
      };
      object? result;
      try {
        result = IrInterpreter.Semantics.Return(operation.Type, new IrInterpreter.Semantics().Evaluate(constant, [], []));
      } catch (IrException) {
        return null;
      }

      return this._function.Constant(operation.Type, result switch {
        bool truth => truth ? 1 : 0,
        ulong number => unchecked((long)number),
        _ => System.Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture)
      });
    }

    private static bool IsWhole(IrType type) => type == IrType.Bool || type.IsInteger;

    private DirValue Constant(IrType type, long bits)
      => IsConstant(type) ? this._function.Constant(type, bits) : throw new NoDirFormException($"a constant of type {type}");

    /// <summary>A constant of the module: a number, or a table, made once in the entry block, which every block can read.</summary>
    private DirValue Table(IrModuleConst constant) {
      if (constant.Type.Element is not { } element)
        return constant.Type.IsString ? throw new NoDirFormException("a constant string") : this.Constant(constant.Type, constant.Values[0]);
      if (this._tables.TryGetValue(constant, out var known))
        return known;

      var values = constant.Values.Select(value => this.Constant(element, value)).ToArray();
      var table = this._function.Append(this._function.Entry, new DirIntrinsic(IrIntrinsicOp.ArrayOf), constant.Type, values);
      this._tables[constant] = table;
      return table;
    }

    /// <summary>The value after an increment or a decrement, as <see cref="IrStep"/> computes it: wrapping, or trapping on overflow.</summary>
    private DirValue Stepped(IrStep step, DirValue before, IReadOnlyList<Origin> origins) {
      var type = step.Type;
      DirValue one;
      if (type.Representation == IrType.F32)
        one = this._function.Constant(type, BitConverter.SingleToInt32Bits(1f));
      else if (type.Representation == IrType.F64)
        one = this._function.Constant(type, BitConverter.DoubleToInt64Bits(1.0));
      else if (type.IsInteger)
        one = this.Constant(type, 1);
      else
        throw new NoDirFormException($"a step of {type}");

      var trap = step.Trap && !type.IsFloat;
      if (type.IsInteger && !type.IsWideInteger) {
        // A step of a narrow integer is one in i32, which no step of a narrow value overflows, narrowed back
        // by wrapping or trapping: arithmetic of the tree is on the wide types alone.
        var wide = this.Append(new DirConvert(IrConversion.Wrap), IrType.I32, [before], origins);
        var sum = this.Append(new DirBinary(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract), IrType.I32, [wide, this.Constant(IrType.I32, 1)], origins);
        return this.Append(new DirConvert(trap ? IrConversion.Trap : IrConversion.Wrap), type, [sum], origins);
      }

      var op = (step.Increment, trap) switch {
        (true, false) => IrBinaryOp.Add,
        (true, true) => IrBinaryOp.AddChecked,
        (false, false) => IrBinaryOp.Subtract,
        _ => IrBinaryOp.SubtractChecked
      };
      return this.Append(new DirBinary(op), type, [before, one], origins);
    }

    private DirValue ShortCircuit(IrBinary logical) {
      var left = this.Expression(logical.Left);
      var right = this.Block("rhs");
      var join = this.Block("join");
      var result = this._function.AddParameter(join, IrType.Bool);
      var decided = this._function.Constant(IrType.Bool, logical.Op == IrBinaryOp.LogicalOr ? 1 : 0);
      this.Terminate(logical.Op == IrBinaryOp.LogicalAnd
        ? new DirBranch(left, new DirEdge(right, []), new DirEdge(join, [decided]))
        : new DirBranch(left, new DirEdge(join, [decided]), new DirEdge(right, [])));
      this.Enter(right);
      this.Jump(join, this.Expression(logical.Right));
      this.Enter(join);
      return result;
    }

    private DirValue Conditional(IrConditional choice) {
      var condition = this.Expression(choice.Condition);
      var then = this.Block("then");
      var otherwise = this.Block("else");
      var join = this.Block("join");
      var result = this._function.AddParameter(join, choice.Type);
      this.Terminate(new DirBranch(condition, new DirEdge(then, []), new DirEdge(otherwise, [])));
      this.Enter(then);
      this.Jump(join, this.Expression(choice.WhenTrue));
      this.Enter(otherwise);
      this.Jump(join, this.Expression(choice.WhenFalse));
      this.Enter(join);
      return result;
    }

  }

}
