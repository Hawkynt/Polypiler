using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// An edge to a block with one argument per parameter of the block (ADR 0100): the arguments are what
/// the parameters hold when the edge is taken.
/// </summary>
/// <param name="Target">The block the edge leads to.</param>
/// <param name="Arguments">The arguments, one per parameter of <paramref name="Target"/>, in order.</param>
public sealed record DirEdge(DirBlock Target, IReadOnlyList<DirValue> Arguments) {

  /// <summary>The arguments, one per parameter of <see cref="Target"/>, in order.</summary>
  public IReadOnlyList<DirValue> Arguments { get; } = Arguments ?? throw new ArgumentNullException(nameof(Arguments));

  /// <summary>An edge to a block without parameters.</summary>
  /// <param name="target">The block.</param>
  /// <returns>The edge.</returns>
  public static DirEdge To(DirBlock target) => new(target, []);

  /// <summary>An edge with its arguments mapped.</summary>
  /// <param name="map">What each argument becomes.</param>
  /// <returns>The edge.</returns>
  internal DirEdge Map(Func<DirValue, DirValue> map) => new(this.Target, [.. this.Arguments.Select(map)]);

}

/// <summary>A case of a <see cref="DirSwitch"/>: the value it matches and the edge taken then.</summary>
/// <param name="Label">The value matched, as a constant of the switched value's type carries it.</param>
/// <param name="Edge">The edge taken.</param>
public sealed record DirSwitchCase(long Label, DirEdge Edge);

/// <summary>How a block ends: the transfer of control that leaves it.</summary>
public abstract record DirTerminator {

  /// <summary>The edges to other blocks, in order: those of a jump, a branch (then, else), a switch (cases, default) or a resolved indirect jump.</summary>
  public abstract IReadOnlyList<DirEdge> Edges { get; }

  /// <summary>The values the terminator reads other than the arguments of its edges.</summary>
  public abstract IReadOnlyList<DirValue> Operands { get; }

  /// <summary>The same terminator with other edges in place of <see cref="Edges"/>, one for one.</summary>
  /// <param name="edges">The edges, as many as <see cref="Edges"/> has.</param>
  /// <returns>The terminator.</returns>
  internal abstract DirTerminator WithEdges(IReadOnlyList<DirEdge> edges);

  /// <summary>The same terminator with every value it reads mapped, the arguments of its edges among them.</summary>
  /// <param name="map">What each value becomes.</param>
  /// <returns>The terminator.</returns>
  internal abstract DirTerminator Map(Func<DirValue, DirValue> map);

}

/// <summary>A jump to one block.</summary>
/// <param name="Target">The edge.</param>
public sealed record DirJump(DirEdge Target) : DirTerminator {

  /// <inheritdoc/>
  public override IReadOnlyList<DirEdge> Edges => [this.Target];

  /// <inheritdoc/>
  public override IReadOnlyList<DirValue> Operands => [];

  internal override DirTerminator WithEdges(IReadOnlyList<DirEdge> edges) => new DirJump(edges[0]);

  internal override DirTerminator Map(Func<DirValue, DirValue> map) => new DirJump(this.Target.Map(map));

}

/// <summary>A branch on a truth value.</summary>
/// <param name="Condition">The <c>bool</c> value tested.</param>
/// <param name="Then">The edge taken when it is true.</param>
/// <param name="Else">The edge taken when it is false.</param>
public sealed record DirBranch(DirValue Condition, DirEdge Then, DirEdge Else) : DirTerminator {

  /// <inheritdoc/>
  public override IReadOnlyList<DirEdge> Edges => [this.Then, this.Else];

  /// <inheritdoc/>
  public override IReadOnlyList<DirValue> Operands => [this.Condition];

  internal override DirTerminator WithEdges(IReadOnlyList<DirEdge> edges) => this with { Then = edges[0], Else = edges[1] };

  internal override DirTerminator Map(Func<DirValue, DirValue> map) => new DirBranch(map(this.Condition), this.Then.Map(map), this.Else.Map(map));

}

/// <summary>A choice among edges by the value of an integer.</summary>
/// <param name="Value">The value switched on.</param>
/// <param name="Cases">The cases, each with a distinct label.</param>
/// <param name="Default">The edge taken when no case matches.</param>
public sealed record DirSwitch(DirValue Value, IReadOnlyList<DirSwitchCase> Cases, DirEdge Default) : DirTerminator {

  /// <summary>The cases, each with a distinct label.</summary>
  public IReadOnlyList<DirSwitchCase> Cases { get; } = Cases ?? throw new ArgumentNullException(nameof(Cases));

  /// <inheritdoc/>
  public override IReadOnlyList<DirEdge> Edges => [.. this.Cases.Select(@case => @case.Edge), this.Default];

  /// <inheritdoc/>
  public override IReadOnlyList<DirValue> Operands => [this.Value];

  internal override DirTerminator WithEdges(IReadOnlyList<DirEdge> edges)
    => new DirSwitch(this.Value, [.. this.Cases.Select((@case, i) => @case with { Edge = edges[i] })], edges[^1]);

  internal override DirTerminator Map(Func<DirValue, DirValue> map)
    => new DirSwitch(map(this.Value), [.. this.Cases.Select(@case => @case with { Edge = @case.Edge.Map(map) })], this.Default.Map(map));

}

/// <summary>
/// A transfer to an address computed at run time: a value of machine code (BIR) whose targets are known
/// as blocks, or not known yet.
/// </summary>
/// <param name="Target">The value the target is computed from.</param>
/// <param name="Targets">The blocks it may reach, each as an edge; <see langword="null"/> while they are not known.</param>
public sealed record DirIndirectJump(DirValue Target, IReadOnlyList<DirEdge>? Targets) : DirTerminator {

  /// <summary>Whether the targets are not known.</summary>
  public bool IsUnresolved => this.Targets is null;

  /// <inheritdoc/>
  public override IReadOnlyList<DirEdge> Edges => this.Targets ?? [];

  /// <inheritdoc/>
  public override IReadOnlyList<DirValue> Operands => [this.Target];

  internal override DirTerminator WithEdges(IReadOnlyList<DirEdge> edges) => this.Targets is null ? this : this with { Targets = edges };

  internal override DirTerminator Map(Func<DirValue, DirValue> map)
    => new DirIndirectJump(map(this.Target), this.Targets is null ? null : [.. this.Targets.Select(edge => edge.Map(map))]);

}

/// <summary>The return from the function, with a value unless the function returns <c>void</c>.</summary>
/// <param name="Value">The value returned; <see langword="null"/> for a function of type <c>void</c>.</param>
public sealed record DirReturn(DirValue? Value) : DirTerminator {

  /// <inheritdoc/>
  public override IReadOnlyList<DirEdge> Edges => [];

  /// <inheritdoc/>
  public override IReadOnlyList<DirValue> Operands => this.Value is { } value ? [value] : [];

  internal override DirTerminator WithEdges(IReadOnlyList<DirEdge> edges) => this;

  internal override DirTerminator Map(Func<DirValue, DirValue> map) => this.Value is { } value ? new DirReturn(map(value)) : this;

}

/// <summary>A trap: the run ends here, as a failed check of the tree ends it.</summary>
public sealed record DirTrap : DirTerminator {

  /// <summary>The one instance.</summary>
  public static DirTrap Instance { get; } = new();

  /// <inheritdoc/>
  public override IReadOnlyList<DirEdge> Edges => [];

  /// <inheritdoc/>
  public override IReadOnlyList<DirValue> Operands => [];

  internal override DirTerminator WithEdges(IReadOnlyList<DirEdge> edges) => this;

  internal override DirTerminator Map(Func<DirValue, DirValue> map) => this;

}
