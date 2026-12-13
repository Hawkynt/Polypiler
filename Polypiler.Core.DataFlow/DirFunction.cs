using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>An instruction as a reader sees it: what it computes, its type and its arguments, each resolved (<see cref="DirFunction.ReplaceUses"/>).</summary>
/// <param name="Result">The value the instruction defines.</param>
/// <param name="Operation">What it computes.</param>
/// <param name="Type">The type of its result; <c>void</c> for one that only has an effect.</param>
/// <param name="Arguments">The arguments, in order.</param>
public sealed record DirInstruction(DirValue Result, DirOperation Operation, IrType Type, IReadOnlyList<DirValue> Arguments);

/// <summary>
/// A function of the data-flow IR (DIR, ADR 0015): blocks of values in SSA form with block parameters in
/// place of phis, and a terminator ending every block (ADR 0100).
/// <para>
/// The function owns a mutable arena of values, instructions and blocks; <see cref="DirValue"/> and
/// <see cref="DirBlock"/> are numbers within it. Every edge passes one argument per parameter of its
/// target; the parameters of the entry block are those of the function. Constants are values of the
/// function, one per type and value, usable in every block. Replacing the uses of a value records an
/// alias that every read resolves, so the replacement costs nothing however many uses there are.
/// </para>
/// </summary>
public sealed class DirFunction {

  private sealed class ValueData {
    public DirValueKind Kind;
    public IrType Type = IrType.Void;
    public string? Name;
    public int Block = -1;
    public DirOperation? Operation;
    public DirValue[] Arguments = [];
    public long Bits;
    public int Alias = -1;
    public IReadOnlyList<Origin> Origins = [];

    public ValueData Copy() => (ValueData)this.MemberwiseClone();
  }

  private sealed class BlockData {
    public string? Name;
    public List<DirValue> Parameters = [];
    public List<DirValue> Instructions = [];
    public DirTerminator? Terminator;
    public List<DirPredecessor> Predecessors = [];

    public BlockData Copy() => new() { Name = this.Name, Parameters = [.. this.Parameters], Instructions = [.. this.Instructions], Terminator = this.Terminator, Predecessors = [.. this.Predecessors] };
  }

  private readonly List<ValueData> _values;
  private readonly List<BlockData> _blocks;
  private readonly Dictionary<(IrType Type, long Bits), DirValue> _constants;

  /// <summary>A function with an entry block and nothing else.</summary>
  /// <param name="name">The name of the function.</param>
  /// <param name="returnType">The type it returns; <c>void</c> for none.</param>
  /// <param name="entryName">The name of the entry block in the text form; <see langword="null"/> for none.</param>
  /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
  public DirFunction(string name, IrType returnType, string? entryName = null) {
    this.Name = !string.IsNullOrEmpty(name) ? name : throw new ArgumentException("A function has a name.", nameof(name));
    this.ReturnType = returnType ?? throw new ArgumentNullException(nameof(returnType));
    this._values = [];
    this._blocks = [new BlockData { Name = entryName }];
    this._constants = [];
  }

  private DirFunction(DirFunction other) {
    this.Name = other.Name;
    this.ReturnType = other.ReturnType;
    this._values = [.. other._values.Select(value => value.Copy())];
    this._blocks = [.. other._blocks.Select(block => block.Copy())];
    this._constants = new(other._constants);
  }

  /// <summary>The name of the function.</summary>
  public string Name { get; }

  /// <summary>The type it returns; <c>void</c> for none.</summary>
  public IrType ReturnType { get; }

  /// <summary>The entry block, whose parameters are the parameters of the function.</summary>
  public DirBlock Entry => new(0);

  /// <summary>The parameters of the function: those of the entry block.</summary>
  public IReadOnlyList<DirValue> Parameters => this._blocks[0].Parameters;

  /// <summary>The blocks, the entry block first.</summary>
  public IReadOnlyList<DirBlock> Blocks => [.. Enumerable.Range(0, this._blocks.Count).Select(index => new DirBlock(index))];

  /// <summary>The number of values the arena holds, those no longer used among them.</summary>
  public int ValueCount => this._values.Count;

  /// <summary>Adds a block.</summary>
  /// <param name="name">The name of the block in the text form; <see langword="null"/> for none.</param>
  /// <returns>The block, without parameters, instructions or terminator.</returns>
  public DirBlock AddBlock(string? name = null) {
    this._blocks.Add(new BlockData { Name = name });
    return new(this._blocks.Count - 1);
  }

  /// <summary>Adds a parameter to a block; one added to the entry block is a parameter of the function.</summary>
  /// <param name="block">The block.</param>
  /// <param name="type">The type of the parameter, not <c>void</c>.</param>
  /// <param name="name">The name of the parameter in the text form; <see langword="null"/> for none.</param>
  /// <returns>The parameter.</returns>
  /// <exception cref="ArgumentException">The block is not one of the function, or the type is <c>void</c>.</exception>
  public DirValue AddParameter(DirBlock block, IrType type, string? name = null) {
    var data = this.Data(block);
    ArgumentNullException.ThrowIfNull(type);
    if (type == IrType.Void)
      throw new ArgumentException("A parameter has a type other than void.", nameof(type));

    var value = this.NewValue(new ValueData { Kind = DirValueKind.Parameter, Type = type, Name = name, Block = block.Index });
    data.Parameters.Add(value);
    return value;
  }

  /// <summary>The constant of a type with a value: the same value for the same type and bits.</summary>
  /// <param name="type">The type: <c>bool</c>, an integer or a floating-point type.</param>
  /// <param name="bits">The value as <see cref="IrConst.Value"/> carries it.</param>
  /// <returns>The value.</returns>
  /// <exception cref="ArgumentException">The type is not one a constant can have.</exception>
  public DirValue Constant(IrType type, long bits) {
    ArgumentNullException.ThrowIfNull(type);
    if (!(type == IrType.Bool || type.IsInteger || type.IsFloat))
      throw new ArgumentException($"A constant is a truth value or a number, not {type}.", nameof(type));

    if (this._constants.TryGetValue((type, bits), out var existing))
      return existing;

    var value = this.NewValue(new ValueData { Kind = DirValueKind.Constant, Type = type, Bits = bits });
    this._constants.Add((type, bits), value);
    return value;
  }

  /// <summary>Appends an instruction to a block.</summary>
  /// <param name="block">The block.</param>
  /// <param name="operation">What the instruction computes.</param>
  /// <param name="type">The type of its result; <c>void</c> for one that only has an effect.</param>
  /// <param name="arguments">The arguments, in order.</param>
  /// <param name="name">The name of the result in the text form; <see langword="null"/> for none.</param>
  /// <returns>The value the instruction defines.</returns>
  /// <exception cref="ArgumentException">The block or an argument is not one of the function.</exception>
  public DirValue Append(DirBlock block, DirOperation operation, IrType type, IReadOnlyList<DirValue> arguments, string? name = null) {
    var data = this.Data(block);
    ArgumentNullException.ThrowIfNull(operation);
    ArgumentNullException.ThrowIfNull(type);
    ArgumentNullException.ThrowIfNull(arguments);
    foreach (var argument in arguments)
      this.Check(argument, nameof(arguments));

    var value = this.NewValue(new ValueData { Kind = DirValueKind.Instruction, Type = type, Name = name, Block = block.Index, Operation = operation, Arguments = [.. arguments] });
    data.Instructions.Add(value);
    return value;
  }

  /// <summary>Ends a block with a terminator, in place of the one it had.</summary>
  /// <param name="block">The block.</param>
  /// <param name="terminator">The terminator; its values and blocks are those of the function.</param>
  /// <exception cref="ArgumentException">The block, or a value or a block the terminator names, is not one of the function.</exception>
  public void SetTerminator(DirBlock block, DirTerminator terminator) {
    var data = this.Data(block);
    ArgumentNullException.ThrowIfNull(terminator);
    foreach (var operand in terminator.Operands)
      this.Check(operand, nameof(terminator));
    foreach (var edge in terminator.Edges) {
      this.Data(edge.Target, nameof(terminator));
      foreach (var argument in edge.Arguments)
        this.Check(argument, nameof(terminator));
    }

    if (data.Terminator is { } old)
      for (var e = 0; e < old.Edges.Count; ++e)
        this._blocks[old.Edges[e].Target.Index].Predecessors.Remove(new DirPredecessor(block, e));

    data.Terminator = terminator;
    for (var e = 0; e < terminator.Edges.Count; ++e)
      this._blocks[terminator.Edges[e].Target.Index].Predecessors.Add(new DirPredecessor(block, e));
  }

  /// <summary>The name of a block in the text form.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The name; <see langword="null"/> for none.</returns>
  public string? NameOf(DirBlock block) => this.Data(block).Name;

  /// <summary>The name of a value in the text form.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The name; <see langword="null"/> for none, which a constant never has.</returns>
  public string? NameOf(DirValue value) => this.Value(value).Name;

  /// <summary>The parameters of a block.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The parameters, in order.</returns>
  public IReadOnlyList<DirValue> ParametersOf(DirBlock block) => this.Data(block).Parameters;

  /// <summary>The instructions of a block, each as the value it defines.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The values, in order.</returns>
  public IReadOnlyList<DirValue> InstructionsOf(DirBlock block) => this.Data(block).Instructions;

  /// <summary>The terminator of a block, with every value it reads resolved.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The terminator; <see langword="null"/> while the block has none.</returns>
  public DirTerminator? TerminatorOf(DirBlock block) => this.Data(block).Terminator?.Map(this.Resolve);

  /// <summary>The edges into a block.</summary>
  /// <param name="block">The block.</param>
  /// <returns>Each edge as the block whose terminator holds it and its index there, in the order they were made.</returns>
  public IReadOnlyList<DirPredecessor> Predecessors(DirBlock block) => [.. this.Data(block).Predecessors];

  /// <summary>What defines a value.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The kind.</returns>
  public DirValueKind KindOf(DirValue value) => this.Value(value).Kind;

  /// <summary>The type of a value.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The type.</returns>
  public IrType TypeOf(DirValue value) => this.Value(value).Type;

  /// <summary>The block that defines a parameter or an instruction.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The block; <see langword="null"/> for a constant or a parameter no longer in its block (<see cref="RemoveParameter"/>).</returns>
  public DirBlock? BlockOf(DirValue value) => this.Value(value).Block is >= 0 and var block ? new DirBlock(block) : null;

  /// <summary>The value of a constant.</summary>
  /// <param name="value">The constant.</param>
  /// <returns>Its bits, as <see cref="IrConst.Value"/> carries them.</returns>
  /// <exception cref="ArgumentException">The value is not a constant.</exception>
  public long ConstantBits(DirValue value) {
    var data = this.Value(value);
    return data.Kind == DirValueKind.Constant ? data.Bits : throw new ArgumentException($"{value} is not a constant.", nameof(value));
  }

  /// <summary>The instruction that defines a value, with its arguments resolved.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The instruction.</returns>
  /// <exception cref="ArgumentException">The value is not defined by an instruction.</exception>
  public DirInstruction InstructionOf(DirValue value) {
    var data = this.Value(value);
    return data.Kind == DirValueKind.Instruction
      ? new DirInstruction(value, data.Operation!, data.Type, [.. data.Arguments.Select(this.Resolve)])
      : throw new ArgumentException($"{value} is not defined by an instruction.", nameof(value));
  }

  /// <summary>Where a value came from: the tree expression or statement it was converted from, with its source location (ADR 0100).</summary>
  /// <param name="value">The value.</param>
  /// <returns>The origins, in order; empty when nothing recorded any.</returns>
  public IReadOnlyList<Origin> OriginsOf(DirValue value) => this.Value(value).Origins;

  /// <summary>Records where a value came from, in place of what was recorded before.</summary>
  /// <param name="value">The value.</param>
  /// <param name="origins">The origins, in order.</param>
  /// <exception cref="ArgumentException">The value is not one of the function.</exception>
  public void SetOrigins(DirValue value, IReadOnlyList<Origin> origins) {
    var data = this.Value(value);
    ArgumentNullException.ThrowIfNull(origins);
    data.Origins = [.. origins];
  }

  /// <summary>Makes every use of a value read another one instead, now and after: an alias every read resolves.</summary>
  /// <param name="value">The value whose uses change.</param>
  /// <param name="replacement">The value they read instead, of the same type.</param>
  /// <remarks>A replacement that already reads <paramref name="value"/> changes nothing, so the aliases never form a cycle.</remarks>
  /// <exception cref="ArgumentException">A value is not one of the function, or the types differ.</exception>
  public void ReplaceUses(DirValue value, DirValue replacement) {
    var data = this.Value(value);
    var target = this.Value(replacement, nameof(replacement));
    if (data.Type != target.Type)
      throw new ArgumentException($"{replacement} has type {target.Type}, but {value} has type {data.Type}.", nameof(replacement));

    // A replacement that already reads the value resolves to what the value resolves to: nothing changes, and no cycle forms.
    var root = this.Resolve(replacement);
    if (root != this.Resolve(value))
      data.Alias = root.Index;
  }

  /// <summary>The value a value stands for after every <see cref="ReplaceUses"/> so far.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The value itself, or the end of its chain of aliases.</returns>
  public DirValue Resolve(DirValue value) {
    this.Check(value, nameof(value));
    var root = value.Index;
    while (this._values[root].Alias >= 0)
      root = this._values[root].Alias;

    // Shorten the chain, so that the next read takes one step.
    for (var current = value.Index; this._values[current].Alias >= 0 && this._values[current].Alias != root;) {
      var next = this._values[current].Alias;
      this._values[current].Alias = root;
      current = next;
    }

    return new DirValue(root);
  }

  /// <summary>Removes a parameter of a block, and its argument from every edge into the block.</summary>
  /// <param name="block">The block, not the entry block, whose parameters are those of the function.</param>
  /// <param name="index">The index of the parameter.</param>
  /// <exception cref="ArgumentException">The block is not one of the function, or is the entry block.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The block has no parameter at <paramref name="index"/>.</exception>
  public void RemoveParameter(DirBlock block, int index) {
    var data = this.Data(block);
    if (block == this.Entry)
      throw new ArgumentException("The parameters of the entry block are those of the function.", nameof(block));
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, data.Parameters.Count);

    this._values[data.Parameters[index].Index].Block = -1;
    data.Parameters.RemoveAt(index);
    foreach (var (predecessor, edge) in data.Predecessors) {
      var source = this._blocks[predecessor.Index];
      var edges = source.Terminator!.Edges.ToArray();
      var arguments = edges[edge].Arguments.ToList();
      if (index < arguments.Count)
        arguments.RemoveAt(index);
      edges[edge] = new DirEdge(edges[edge].Target, arguments);
      source.Terminator = source.Terminator.WithEdges(edges);
    }
  }

  /// <summary>Removes an instruction from its block; the value stays a number of the function, defined nowhere.</summary>
  /// <param name="value">The instruction, which nothing reads any more.</param>
  /// <remarks>A read of it that remains has no definition, which <c>DirVerifier</c> refuses (<c>PLY4101</c>).</remarks>
  /// <exception cref="ArgumentException">The value is not an instruction of a block of the function.</exception>
  public void RemoveInstruction(DirValue value) {
    var data = this.Value(value);
    if (data.Kind != DirValueKind.Instruction || data.Block < 0)
      throw new ArgumentException($"{value} is no instruction of a block of '{this.Name}'.", nameof(value));

    this._blocks[data.Block].Instructions.Remove(value);
    data.Block = -1;
  }

  /// <summary>A copy of the function, which changes independently of this one.</summary>
  /// <returns>The copy, with the same numbers for the same values and blocks.</returns>
  public DirFunction Clone() => new(this);

  /// <summary>The arguments of an instruction, set after it was appended: for a reader that meets a use before its definition.</summary>
  /// <param name="value">The instruction.</param>
  /// <param name="arguments">The arguments, in order.</param>
  internal void SetArguments(DirValue value, IReadOnlyList<DirValue> arguments) {
    foreach (var argument in arguments)
      this.Check(argument, nameof(arguments));
    this.Value(value).Arguments = [.. arguments];
  }

  /// <summary>The arguments of an instruction as written, before any alias is resolved.</summary>
  /// <param name="value">The instruction.</param>
  /// <returns>The arguments.</returns>
  internal IReadOnlyList<DirValue> RawArguments(DirValue value) => this.Value(value).Arguments;

  /// <summary>The terminator of a block as written, before any alias is resolved.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The terminator, or <see langword="null"/>.</returns>
  internal DirTerminator? RawTerminator(DirBlock block) => this.Data(block).Terminator;

  /// <summary>The value a value is an alias of, before resolution.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The value it reads, or <see langword="null"/> for none.</returns>
  internal DirValue? AliasOf(DirValue value) => this.Value(value).Alias is >= 0 and var alias ? new DirValue(alias) : null;

  /// <summary>Sets the alias of a value as read from bytes, which hold only chains that end.</summary>
  /// <param name="value">The value.</param>
  /// <param name="alias">The value it reads.</param>
  internal void SetAlias(DirValue value, DirValue alias) {
    this.Check(alias, nameof(alias));
    this.Value(value).Alias = alias.Index;
  }

  /// <summary>Adds a parameter that is in no block any more (<see cref="RemoveParameter"/>), as read from bytes.</summary>
  /// <param name="type">The type.</param>
  /// <param name="name">The name.</param>
  /// <returns>The value.</returns>
  internal DirValue AddDetachedParameter(IrType type, string? name)
    => this.NewValue(new ValueData { Kind = DirValueKind.Parameter, Type = type, Name = name });

  /// <summary>Adds an instruction that is in no block any more (<see cref="RemoveInstruction"/>), as read from bytes.</summary>
  /// <param name="operation">What it computes.</param>
  /// <param name="type">The type of its result.</param>
  /// <param name="name">The name.</param>
  /// <returns>The value.</returns>
  internal DirValue AddDetachedInstruction(DirOperation operation, IrType type, string? name)
    => this.NewValue(new ValueData { Kind = DirValueKind.Instruction, Type = type, Name = name, Operation = operation });

  private DirValue NewValue(ValueData data) {
    this._values.Add(data);
    return new DirValue(this._values.Count - 1);
  }

  private BlockData Data(DirBlock block, string parameter = "block")
    => block.Index >= 0 && block.Index < this._blocks.Count ? this._blocks[block.Index] : throw new ArgumentException($"{block} is not a block of '{this.Name}'.", parameter);

  private ValueData Value(DirValue value, string parameter = "value")
    => value.Index >= 0 && value.Index < this._values.Count ? this._values[value.Index] : throw new ArgumentException($"{value} is not a value of '{this.Name}'.", parameter);

  private void Check(DirValue value, string parameter) => this.Value(value, parameter);

}
