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
      return new Builder(module, function).Run();
    } catch (NoDirFormException refusal) {
      diagnostics.Add(DataFlowDiagnostics.StaysTreeFor(function.Name, refusal.Construct));
      return null;
    }
  }

  /// <summary>
  /// Converts the functions of a module: every one that converts and whose calls all name functions that
  /// convert too, so that the module runs without the tree.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="diagnostics">Receives <c>PLY4107</c> for each function that stays a tree.</param>
  /// <returns>The module of the functions in DIR, in the order of the tree.</returns>
  public static DirModule Convert(IrModule module, ICollection<Diagnostic> diagnostics) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(diagnostics);
    var converted = new Dictionary<string, DirFunction>(StringComparer.Ordinal);
    foreach (var function in module.Functions)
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

  /// <summary>A construct with no DIR form, which leaves the function a tree.</summary>
  private sealed class NoDirFormException(string construct) : Exception(construct) {

    public string Construct { get; } = construct;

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
    private readonly Dictionary<DirBlock, List<(IrLocal Local, DirValue Parameter)>> _incomplete = [];
    private readonly Stack<(DirBlock Break, DirBlock? Continue)> _targets = new();
    private readonly Dictionary<IrModuleConst, DirValue> _tables = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
    private IReadOnlyList<Origin> _statement = [];
    private DirBlock _current;

    public Builder(IrModule module, IrFunction function) {
      this._module = module;
      this._tree = function;
      this._function = new DirFunction(function.Name, function.ReturnType, "entry");
      this._names["entry"] = 1;
      this._callable = new HashSet<string>(module.Functions.Select(candidate => candidate.Name), StringComparer.Ordinal);
      this._memory = [.. IrTree.Nodes(function.Body).OfType<IrIntrinsic>()
        .Where(intrinsic => intrinsic.Op == IrIntrinsicOp.AddressOf && intrinsic.Arguments is [IrLocalRef])
        .Select(intrinsic => ((IrLocalRef)intrinsic.Arguments[0]).Local)];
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
      => this._function.SetTerminator(this._current, this._unreachable.Contains(this._current) ? DirTrap.Instance : terminator);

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

    private void Write(IrLocal local, DirValue value) => this._definitions[(local, this._current)] = value;

    private DirValue Read(IrLocal local, DirBlock block)
      => this._definitions.TryGetValue((local, block), out var value) ? this._function.Resolve(value) : this.ReadRecursive(local, block);

    private DirValue ReadRecursive(IrLocal local, DirBlock block) {
      var predecessors = this._function.Predecessors(block);
      DirValue value;
      if (!this._sealed.Contains(block)) {
        value = this._function.AddParameter(block, local.Type, this.Unique(local.Name));
        if (!this._incomplete.TryGetValue(block, out var pending))
          this._incomplete[block] = pending = [];
        pending.Add((local, value));
      } else if (predecessors.Count == 1) {
        value = this.Read(local, predecessors[0].Block);
      } else if (predecessors.Count == 0) {
        // No definition reaches: only code no edge reaches, which reads what it likes, as the tree never runs it.
        value = this.Zero(local.Type) ?? throw new NoDirFormException($"a read of '{local.Name}' where it may hold no value");
      } else {
        value = this._function.AddParameter(block, local.Type, this.Unique(local.Name));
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
      var condition = this.Expression(choice.Condition);
      var then = this.Block("then");
      var otherwise = choice.Else is null ? null : (DirBlock?)this.Block("else");
      var join = this.Block("join");
      this.Terminate(new DirBranch(condition, new DirEdge(then, []), new DirEdge(otherwise ?? join, [])));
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

    /// <summary>Continues in a block whose predecessors are all known.</summary>
    private void Enter(DirBlock block) {
      this.Seal(block);
      this._current = block;
    }

    private void While(IrWhile loop) {
      var header = this.Block("loop");
      var body = this.Block("body");
      var exit = this.Block("exit");
      this.Jump(header);
      this._current = header;
      this.Terminate(new DirBranch(this.Expression(loop.Condition), new DirEdge(body, []), new DirEdge(exit, [])));
      this.Enter(body);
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
      this._current = body;
      this._targets.Push((exit, test));
      this.Statements(loop.Body);
      this._targets.Pop();
      this.Jump(test);
      this.Enter(test);
      this.Terminate(new DirBranch(this.Expression(loop.Condition), new DirEdge(body, []), new DirEdge(exit, [])));
      this.Seal(body);
      this.Enter(exit);
    }

    private void For(IrFor loop) {
      var header = this.Block("loop");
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
      var value = this.Expression(selection.Value);
      var sections = selection.Sections.Select(_ => this.Block("case")).ToArray();
      var exit = this.Block("exit");
      var cases = new List<DirSwitchCase>();
      var fallback = exit;
      for (var index = 0; index < sections.Length; ++index) {
        cases.AddRange(selection.Sections[index].Labels.Select(label => new DirSwitchCase(label, new DirEdge(sections[index], []))));
        if (selection.Sections[index].IsDefault && fallback == exit)
          fallback = sections[index];
      }

      this.Terminate(new DirSwitch(value, cases, new DirEdge(fallback, [])));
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
          return this.Append(new DirBinary(binary.Op), binary.Type, [left, right], origins);
        }
        case IrUnary unary:
          return this.Append(new DirUnary(unary.Op), unary.Type, [this.Expression(unary.Operand)], origins);
        case IrConvert conversion:
          return this.Append(new DirConvert(conversion.Contract), conversion.Type, [this.Expression(conversion.Operand)], origins);
        case IrConditional choice:
          return this.Conditional(choice);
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
