using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The tables of a module that have more than one name (#4807), which <see cref="CppTables"/> takes for a use that may write
/// them: <c>const RC = ROWS;</c> is <c>ROWS</c> itself, and a table in the list of another one, <c>const BOXES = [BOX0, BOX1];</c>,
/// is a row of it, <c>BOXES[0]</c>. What is
/// read stays the same object; <see cref="CppComputedTables"/> takes only what is a table then.
/// </summary>
internal sealed class CppTableNames : CppMapper {

  private readonly Dictionary<IrGlobal, IrGlobal> _globals = new(ReferenceEqualityComparer.Instance);

  /// <summary>What a variable that is gone is read from: another one, or the row of it with this index.</summary>
  private readonly Dictionary<IrGlobal, (IrGlobal Holder, int? Row)> _places;

  private CppTableNames(Dictionary<IrGlobal, (IrGlobal Holder, int? Row)> places) => this._places = places;

  /// <summary>The variables that are another name of an array of numbers or rows, or a list of such variables, none of them ever given another value.</summary>
  /// <param name="module">The module.</param>
  /// <param name="assigned">The variables that may be given another value.</param>
  public static HashSet<string> Holders(IrModule module, IReadOnlySet<object> assigned) {
    var named = module.Globals.SelectMany(global => CppComputedTables.Named(global.Initializer)).GroupBy(global => global, ReferenceEqualityComparer.Instance).ToDictionary(names => names.Key!, names => names.Count(), ReferenceEqualityComparer.Instance);
    // A class keeps its static fields, with what their first values name.
    var kept = CppComputedTables.OfFields(module);
    bool IsFixed(IrGlobal global) => !global.IsVolatile && !assigned.Contains(global) && CppComputedTables.IsTable(global.Type);
    return [.. module.Globals.Where(global => IsFixed(global) && !kept.Contains(global)).Where(global => global.Initializer is IrGlobalRef { Global: var same }
      ? IsFixed(same) && same.Type == global.Type
      // A row that is in two lists is one object, and each first value is computed in order.
      : Rows(global.Initializer) is { } rows && rows.All(row => IsFixed(row) && named[row] == 1)).Select(global => global.Name)];
  }

  /// <summary>The variables a list names, where it has nothing else; <see langword="null"/> for any other value.</summary>
  internal static IReadOnlyList<IrGlobal>? Rows(IrExpr? value) => CppTables.Listed(value) is { Count: > 0 } rows && rows.All(row => row is IrGlobalRef)
    ? [.. rows.Cast<IrGlobalRef>().Select(row => row.Global)]
    : null;

  /// <summary>The variable a holder is once it is joined: the one it names, or itself.</summary>
  public static string Named(IrModule module, string holder) => module.Globals.First(global => global.Name == holder).Initializer is IrGlobalRef { Global.Name: var same } ? Named(module, same) : holder;

  /// <summary>The module with one name for each table of the holders.</summary>
  /// <param name="module">The module.</param>
  /// <param name="holders">The names of the holders.</param>
  public static IrModule Joined(IrModule module, IReadOnlySet<string> holders) {
    var places = new Dictionary<IrGlobal, (IrGlobal Holder, int? Row)>(ReferenceEqualityComparer.Instance);
    foreach (var holder in module.Globals.Where(global => holders.Contains(global.Name)))
      if (holder.Initializer is IrGlobalRef { Global: var same })
        places[holder] = (same, null);
      else
        foreach (var (row, index) in Rows(holder.Initializer)!.Select((row, index) => (row, index)))
          places[row] = (holder, index);

    return new CppTableNames(places).Run(module);
  }

  private IrModule Run(IrModule module) {
    foreach (var global in module.Globals.Where(global => !this._places.ContainsKey(global)))
      this._globals[global] = CppComputedTables.Named(global.Initializer).Any(named => this._places.ContainsKey(named) || !ReferenceEquals(this._globals[named], named))
        ? global with { Initializer = Rows(global.Initializer) is { } rows && this.AreIn(rows, global) ? this.Listed(global.Initializer!) : this.Value(global.Initializer!) }
        : global;

    return module with {
      Globals = [.. module.Globals.Where(this._globals.ContainsKey).Select(global => this._globals[global])],
      Functions = [.. module.Functions.Select(function => function with { Body = this.Block(function.Body) })]
    };
  }

  /// <summary>Whether variables are the rows of a holder.</summary>
  private bool AreIn(IReadOnlyList<IrGlobal> rows, IrGlobal holder) => this._places.TryGetValue(rows[0], out var place) && ReferenceEquals(place.Holder, holder);

  /// <summary>A list with the first values of the variables it names.</summary>
  private IrExpr Listed(IrExpr list) => list switch {
    IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [var array] } made => made with { Arguments = [this.Listed(array)] },
    _ => IrTree.With(list, [.. IrTree.Operands(list).Select(row => this.Value(((IrGlobalRef)row).Global.Initializer!))])
  };

  protected override IrStmt Statement(IrStmt statement) => base.Statement(statement) switch {
    IrGlobalAssign assign => assign with { Global = this._globals[assign.Global] },
    var other => other
  };

  protected override IrExpr Value(IrExpr expression) => expression is IrGlobalRef { Global: var global } ? this.Place(global) with { Origins = expression.Origins } : this.Inside(expression);

  /// <summary>What a variable is read from, each time a node of its own, as the writer knows an expression by its node.</summary>
  private IrExpr Place(IrGlobal global) {
    if (!this._places.TryGetValue(global, out var place))
      return new IrGlobalRef(this._globals[global]);

    var holder = this.Place(place.Holder);
    return place.Row is not { } row ? holder
      : holder.Type.IsArray ? new IrArrayLoad(holder, new IrConst(IrType.I32, row))
      : new IrCollection(IrCollectionOp.ListGet, global.Type, [holder, new IrConst(IrType.I32, row)]);
  }

}
