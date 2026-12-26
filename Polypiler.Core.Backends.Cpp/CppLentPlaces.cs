using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The places a string, a container or an integer of any size (#3350) is lent from (#3226), and an object or a function value called through (#3297). C++ passes both by reference, and a reference to
/// a field, a global, an element or a variable a closure captures reads the new value once the place is given
/// one, and reads freed storage once the object or the list that holds the place is let go. A call is safe
/// where the module gives none of the places on the way another value, or where the function called writes none.
/// </summary>
internal sealed class CppLentPlaces {

  private readonly HashSet<object> _replaced = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<(string Function, IrLocal Local)> _variables = [];
  private readonly HashSet<string> _slots;
  private readonly IrEffectTable _effects;

  /// <summary>Asks about the calls of a module.</summary>
  /// <param name="module">The module.</param>
  /// <param name="slots">The methods a call may reach another one by, or be reached by from another one.</param>
  public CppLentPlaces(IrModule module, IEnumerable<string> slots) {
    this._effects = IrEffectQuery.Of(module);
    this._slots = [.. slots];
  }

  /// <summary>Records that a field is given a value after the constructor of its object did.</summary>
  public void Replace(IrField field) => this._replaced.Add(field);

  /// <summary>Records that a global is given another value.</summary>
  public void Replace(IrGlobal global) => this._replaced.Add(global);

  /// <summary>Records that a variable a closure captures is given another value.</summary>
  public void Replace(string function, IrLocal local) => this._variables.Add((function, local));

  /// <summary>Whether a call may give a place on the way to an argument another value while the parameter reads it.</summary>
  /// <param name="function">The function that calls.</param>
  /// <param name="argument">The argument.</param>
  /// <param name="called">The function called; <c>null</c> for a function value, which may do anything.</param>
  /// <param name="isWritten">Whether the module changes the elements of a container after it was made.</param>
  public bool MayBeReplaced(string function, IrExpr argument, string? called, Func<IrExpr, bool> isWritten) {
    var way = this.Way(function, argument, isWritten).ToList();
    if (!way.Any(step => step.IsReplaced))
      return false;

    // A call of a virtual slot may run a method below it.
    var effects = called is null || this._slots.Contains(called) ? IrEffects.Unknown : this._effects.Function(called);
    return effects.WritesEverything || way.Any(step => effects.Writes.Contains(step.Place));
  }

  /// <summary>
  /// The places on the way to a value, from the value outwards. What a call gives is held by the statement,
  /// and an object a variable names by the variable: the way ends there.
  /// </summary>
  private IEnumerable<(IrPlace Place, bool IsReplaced)> Way(string function, IrExpr value, Func<IrExpr, bool> isWritten) {
    IEnumerable<(IrPlace, bool)> On(IrExpr next) => this.Way(function, next, isWritten);
    IEnumerable<(IrPlace, bool)> Element(IrExpr container)
      => On(container).Prepend((new(IrPlaceKind.Elements, container.Type.Element!.ToString()), isWritten(container)));

    return value switch {
      IrLocalRef { Local: var local } => [(new(IrPlaceKind.Local, local.Name), this._variables.Contains((function, local)))],
      IrBind { Local: var local } => [(new(IrPlaceKind.Local, local.Name), this._variables.Contains((function, local)))],
      IrGlobalRef { Global: var global } => [(new(IrPlaceKind.Global, global.Name), this._replaced.Contains(global))],
      IrFieldLoad load => On(load.Target).Prepend((new(IrPlaceKind.Field, load.Field.Name), this._replaced.Contains(load.Field))),
      IrArrayLoad load => Element(load.Array),
      IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } load => Element(load.Arguments[0]),
      IrConditional choice => On(choice.WhenTrue).Concat(On(choice.WhenFalse)),
      IrCoalesce choice => On(choice.Value).Concat(On(choice.Fallback)),
      IrUnwrap unwrap => On(unwrap.Value),
      IrUnionValue part => On(part.Value),
      _ => []
    };
  }

}
