using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Manager;

/// <summary>
/// Memory a store may have changed: the array or object a variable holds, or <see cref="Unknown"/> - any
/// memory at all. A fact read from memory is dropped by <see cref="AnalysisManager.InvalidateRegion"/>
/// when its region may overlap the one written.
/// </summary>
/// <param name="Base">The variable holding the array or object; <see langword="null"/> for any memory.</param>
public sealed record MemoryRegion(IrLocal? Base) {

  /// <summary>Any memory: what a store through an unknown pointer may change.</summary>
  public static MemoryRegion Unknown { get; } = new((IrLocal?)null);

  /// <summary>The memory a variable's array or object occupies.</summary>
  /// <param name="local">The variable.</param>
  /// <returns>The region.</returns>
  public static MemoryRegion Of(IrLocal local) {
    ArgumentNullException.ThrowIfNull(local);
    return new(local);
  }

  /// <summary>Whether the region is any memory.</summary>
  public bool IsUnknown => this.Base is null;

  /// <summary>
  /// The regions an expression reads: an element or field of a variable reads that variable's region,
  /// every other node that is no pure arithmetic over variables and constants - a call, a load through an
  /// expression, a global - reads <see cref="Unknown"/>. Pure arithmetic reads none.
  /// </summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The regions, each once.</returns>
  public static IReadOnlySet<MemoryRegion> Read(IrExpr expression) {
    ArgumentNullException.ThrowIfNull(expression);
    var regions = new HashSet<MemoryRegion>();
    foreach (var node in IrTree.Nodes(expression))
      switch (node) {
        case IrConst or IrLocalRef or IrUnary or IrBinary or IrConvert or IrConditional:
          break;
        case IrArrayLoad { Array: IrLocalRef array }:
          regions.Add(Of(array.Local));
          break;
        case IrFieldLoad { Target: IrLocalRef target }:
          regions.Add(Of(target.Local));
          break;
        default:
          regions.Add(Unknown);
          break;
      }

    return regions;
  }

  /// <summary>The region in words: the variable's name, or <c>unknown</c>.</summary>
  /// <returns>The text.</returns>
  public override string ToString() => this.Base?.Name ?? "unknown";

}

/// <summary>Decides whether two regions may share memory, for <see cref="AnalysisManager.InvalidateRegion"/>.</summary>
public interface IAliasOracle {

  /// <summary>Whether two known regions may overlap; asked only when neither is <see cref="MemoryRegion.Unknown"/>.</summary>
  /// <param name="first">One region.</param>
  /// <param name="second">The other.</param>
  /// <returns><see langword="false"/> only when they never share a byte.</returns>
  bool MayOverlap(MemoryRegion first, MemoryRegion second);

}

/// <summary>
/// Which variables a fact of a function may rest on, for value-level and region-level invalidation: a
/// variable written from others rests on them (data), and every variable rests on what any statement that
/// holds blocks - a branch, a loop, a switch, a try with filters, a using - reads (control); the value a
/// return, a store or an expression statement computes steers no fact. So a fact is dropped
/// whenever anything that could change it is declared changed, at the price of dropping more than needed
/// when a changed variable steers control.
/// </summary>
internal sealed class Influence {

  private readonly Dictionary<IrLocal, HashSet<IrLocal>> _sources = [];
  private readonly Dictionary<IrLocal, HashSet<MemoryRegion>> _regions = [];
  private readonly HashSet<IrLocal> _steering = [];
  private readonly HashSet<MemoryRegion> _steeringRegions = [];
  private readonly Dictionary<IrLocal, IReadOnlySet<IrLocal>> _closures = [];

  public Influence(IrFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    this.Walk(function.Body);
  }

  /// <summary>The variables and regions a fact of a value may rest on.</summary>
  public (IReadOnlySet<IrLocal> Variables, IReadOnlySet<MemoryRegion> Regions) Of(IrExpr value) {
    var variables = new HashSet<IrLocal>();
    foreach (var local in Reads(value).Concat(this._steering))
      variables.UnionWith(this.Closure(local));

    var regions = new HashSet<MemoryRegion>(MemoryRegion.Read(value));
    regions.UnionWith(this._steeringRegions);
    foreach (var local in variables)
      if (this._regions.TryGetValue(local, out var read))
        regions.UnionWith(read);

    return (variables, regions);
  }

  private IReadOnlySet<IrLocal> Closure(IrLocal local) {
    if (this._closures.TryGetValue(local, out var known))
      return known;

    var closure = new HashSet<IrLocal> { local };
    var work = new Stack<IrLocal>([local]);
    while (work.Count > 0)
      if (this._sources.TryGetValue(work.Pop(), out var sources))
        foreach (var source in sources)
          if (closure.Add(source))
            work.Push(source);

    return this._closures[local] = closure;
  }

  private static IEnumerable<IrLocal> Reads(IrExpr expression) => IrTree.Nodes(expression).OfType<IrLocalRef>().Select(reference => reference.Local);

  private void Walk(IrBlock block) {
    foreach (var statement in block.Statements) {
      switch (statement) {
        case IrDeclare { Initializer: { } value } declare:
          this.Data(declare.Local, value);
          break;
        case IrAssign assign:
          this.Data(assign.Local, assign.Value);
          break;
        case not IrBlock when IrTree.Blocks(statement).Count > 0:
          foreach (var expression in IrTree.Expressions(statement)) {
            this._steering.UnionWith(Reads(expression));
            this._steeringRegions.UnionWith(MemoryRegion.Read(expression));
          }

          break;
      }

      foreach (var expression in IrTree.Expressions(statement))
        foreach (var written in Dataflow.TreeDataflow<Constant.ConstantFact>.Writes(expression))
          this.Data(written, expression);

      foreach (var inner in IrTree.Blocks(statement))
        this.Walk(inner);
    }
  }

  private void Data(IrLocal written, IrExpr value) {
    if (!this._sources.TryGetValue(written, out var sources))
      this._sources[written] = sources = [];

    sources.UnionWith(Reads(value));
    if (!this._regions.TryGetValue(written, out var regions))
      this._regions[written] = regions = [];

    regions.UnionWith(MemoryRegion.Read(value));
  }

}
