using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The numbers that only get smaller (#4878): <c>i</c> of <c>for (let i = a.length - 1; i &gt;= 0; i--)</c> is below the length
/// in every pass, as no step makes it larger. Whether it is from 0 on is not asked here; its range tells.
/// </summary>
internal sealed partial class CppListStores {

  /// <summary>The steps down that are known not to wrap, which would make the smallest number the largest one.</summary>
  private sealed class Steps : CppRangeWalk {

    private readonly Dictionary<IrExpr, bool> _fits = new(ReferenceEqualityComparer.Instance);

    public Steps(IrModule module) => this.Walk(module, DefaultBudget);

    /// <summary>Whether a difference is the exact one wherever it stands.</summary>
    public bool Fits(IrExpr difference) => this._fits.GetValueOrDefault(difference);

    protected override void Note(IrExpr node, FactState<ValueRange>? state) {
      if (node is IrBinary { Op: IrBinaryOp.Subtract, Left: IrLocalRef, Type.IsInteger: true } step)
        this._fits[node] = this._fits.GetValueOrDefault(node, true) && state is not null && ValueRange.Of(step.Type).Covers(Exact(step, state));
    }

  }

  /// <summary>A place whose length a number is below, or only not above.</summary>
  private readonly record struct Bound(Place List, bool IsBelow);

  /// <summary>By how much a variable is given less than it was; <see langword="null"/> for any other value and where the step may wrap.</summary>
  private Int128? StepOf(IrLocal local, IrExpr value) => value is IrBinary { Op: IrBinaryOp.Subtract, Left: IrLocalRef { Local: var from }, Right: var by }
    && from == local && CppNamedNumbers.Of(by) is { } step && step >= 0 && this._steps.Value.Fits(value) ? step : null;

  /// <summary>The variables that a loop gives nothing but less than they were.</summary>
  private IEnumerable<IrLocal> Falling(IrStmt loop) {
    var others = new HashSet<IrLocal>();
    var fallen = new HashSet<IrLocal>();
    foreach (var statement in Statements(new([loop]))) {
      if (statement is IrAssign assignment)
        (this.StepOf(assignment.Local, assignment.Value) is null ? others : fallen).Add(assignment.Local);
      else if (statement is IrDeclare declaration)
        others.Add(declaration.Local);
      else if (statement is IrForEachCollection each)
        others.UnionWith(new[] { each.Element, each.Value }.OfType<IrLocal>());

      others.UnionWith(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Select(WrittenBy).OfType<IrLocal>());
    }

    return fallen.Where(local => !others.Contains(local) && !this._captured.Contains(local));
  }

  /// <summary>The variable an expression itself writes.</summary>
  private static IrLocal? WrittenBy(IrExpr node) => node switch {
    IrBind bind => bind.Local,
    IrStep { Target: IrLocalRef stepped } => stepped.Local,
    _ => null
  };

  /// <summary>What a variable is known to be below or not above.</summary>
  private List<Bound> BoundsOf(IrLocal local, State state) => [
    .. this.Below(new IrLocalRef(local), state).Select(place => new Bound(place, true)),
    .. state.NotAbove.Where(known => known.Number == local).Select(known => new Bound(known.List, false))
  ];

  /// <summary>What a variable is below or not above once it is given a value.</summary>
  private List<Bound> BoundsOf(IrLocal local, IrExpr value, State state) => this.StepOf(local, value) is { } step
    ? [.. this.BoundsOf(local, state).Select(bound => bound with { IsBelow = bound.IsBelow || step > 0 })]
    : [.. this.Below(value, state).Select(place => new Bound(place, true)), .. this.NotAbove(value, state).Select(place => new Bound(place, false))];

  /// <summary>The places whose length a number is below: a length less a constant, the smaller of two numbers, or a variable that is known to be.</summary>
  private IEnumerable<Place> Below(IrExpr number, State state) => Bare(number, isExact: true) switch {
    IrLocalRef variable when this.IndexOf(variable, state) is { } index && (this._elements is null ? index : Bare(index)) is var known
      => state.Inside.Select(inside => inside.List).Distinct().Where(place => state.IsInside(place, known)),
    IrBinary { Op: IrBinaryOp.Subtract, Type.IsSigned: true } less when CppLengthTerm.Constant(less.Right) is { } constant && constant >= 1 && this.MeasuredBy(less.Left, state) is { } from => [from],
    IrIntrinsic { Op: IrIntrinsicOp.Min, Type.IsSigned: true, Arguments: [var first, var second] } => this.Below(first, state).Concat(this.Below(second, state)),
    _ => []
  };

  /// <summary>
  /// Whether an index is less than a number that is not above the length of a place: <c>i - 1</c>. One that wraps is no index
  /// of 0 to 2^31 by its range, as no difference has fewer than 32 bits.
  /// </summary>
  private bool IsLess(Place place, IrExpr index, State state) => Bare(index) is IrBinary { Op: IrBinaryOp.Subtract, Type.IsInteger: true } less
    && CppLengthTerm.Constant(less.Right) is { } constant && constant >= 1 && this.NumberOf(less.Left, state) is { } number
    && (state.IsInside(place, number) || (number is IrLocalRef { Local: var local } && state.NotAbove.Contains((local, place))));

  /// <summary>Notes what a variable is below or not above from here on, but for what the change that gave it its value takes away.</summary>
  private static void Keep(IrLocal local, List<Bound> bounds, Changes changes, State state) {
    foreach (var bound in bounds.Where(bound => !State.IsGone(bound.List, changes))) {
      state.NotAbove.Add((local, bound.List));
      if (bound.IsBelow)
        state.Inside.Add((bound.List, new IrLocalRef(local)));
    }
  }

}
