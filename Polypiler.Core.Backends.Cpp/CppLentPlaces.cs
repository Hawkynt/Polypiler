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
  private readonly CppCallEffects _calls;
  private readonly IReadOnlyDictionary<string, IrFunction> _functions;

  /// <summary>The types of the fields and the globals of a name, which the effects of a function name them by.</summary>
  private readonly ILookup<IrPlace, IrType> _types;

  /// <summary>The names of the types whose values hold places of other types.</summary>
  private readonly HashSet<string> _structs;

  /// <summary>Asks about the calls of a module.</summary>
  /// <param name="module">The module.</param>
  /// <param name="functions">Its functions by their names.</param>
  /// <param name="slots">The pairs of methods where a call of the first may run the second.</param>
  public CppLentPlaces(IrModule module, IReadOnlyDictionary<string, IrFunction> functions, IReadOnlyList<(string First, string Second)> slots) {
    this._effects = IrEffectQuery.Of(module);
    this._calls = new(module, this._effects, functions, slots);
    this._functions = functions;
    this._structs = [.. module.Types.OfType<IrStructType>().Select(type => IrType.Struct(type).ToString())];
    this._slots = [.. slots.SelectMany(slot => new[] { slot.First, slot.Second })];
    this._types = module.Types.SelectMany(type => (type as IrStructType)?.Fields ?? (type as IrClassType)?.Fields ?? [])
      .Select(field => (Place: new IrPlace(IrPlaceKind.Field, field.Name), field.Type))
      .Concat(module.Globals.Select(global => (Place: new IrPlace(IrPlaceKind.Global, global.Name), global.Type)))
      .ToLookup(entry => entry.Place, entry => entry.Type);
  }

  /// <summary>Records that a field is given a value after the constructor of its object did.</summary>
  public void Replace(IrField field) => this._replaced.Add(field);

  /// <summary>Records that a global is given another value.</summary>
  public void Replace(IrGlobal global) => this._replaced.Add(global);

  /// <summary>Records that a variable a closure captures, or a function takes by reference, is given another value.</summary>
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

    if (called is null)
      return true;

    // A call of a virtual slot may run a method below it, and the summaries take a list operation for a write of every place.
    var effects = this._effects.Function(called);
    var writes = effects.WritesEverything || this._slots.Contains(called) ? this._calls.Writes(called) : effects.Writes;
    return writes is null || way.Any(step => writes.Contains(step.Place) || (step.IsReplaced && writes.Any(written => this.MayName(written, step.Place, step.Type, called))));
  }

  /// <summary>
  /// Whether a write of a function may be one of a place under another name (#3518): one of the two is what a
  /// parameter passed by reference names, which is any place of its type, or a struct that has one.
  /// </summary>
  private bool MayName(IrPlace written, IrPlace place, IrType type, string called) {
    bool Has(IrType other) => other.IsStruct || other == type;
    if (written.Kind == IrPlaceKind.Referent)
      return Has(this._functions[called].Parameters.First(parameter => parameter.Name == written.Name).Type);

    return place.Kind == IrPlaceKind.Referent && written.Kind switch {
      IrPlaceKind.Elements => written.Name == type.ToString() || this._structs.Contains(written.Name),
      _ => this._types[written].Any(Has)
    };
  }

  /// <summary>
  /// The places on the way to a value, from the value outwards. What a call gives is held by the statement,
  /// and an object a variable names by the variable: the way ends there.
  /// </summary>
  private IEnumerable<(IrPlace Place, bool IsReplaced, IrType Type)> Way(string function, IrExpr value, Func<IrExpr, bool> isWritten) {
    IEnumerable<(IrPlace, bool, IrType)> On(IrExpr next) => this.Way(function, next, isWritten);
    IEnumerable<(IrPlace, bool, IrType)> Element(IrExpr container)
      => On(container).Prepend((new(IrPlaceKind.Elements, container.Type.Element!.ToString()), isWritten(container), container.Type.Element!));

    return value switch {
      IrLocalRef { Local: var local } => [(new(IrPlaceKind.Local, local.Name), this._variables.Contains((function, local)), local.Type)],
      IrRefLoad { Reference: var reference } => [(new(IrPlaceKind.Referent, reference.Name), true, reference.Type)],
      IrBind { Local: var local } => [(new(IrPlaceKind.Local, local.Name), this._variables.Contains((function, local)), local.Type)],
      IrGlobalRef { Global: var global } => [(new(IrPlaceKind.Global, global.Name), this._replaced.Contains(global), global.Type)],
      IrFieldLoad load => On(load.Target).Prepend((new(IrPlaceKind.Field, load.Field.Name), this._replaced.Contains(load.Field), load.Field.Type)),
      IrArrayLoad load => Element(load.Array),
      IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } load => Element(load.Arguments[0]),
      IrConditional choice => On(choice.WhenTrue).Concat(On(choice.WhenFalse)),
      IrCoalesce choice => On(choice.Value).Concat(On(choice.Fallback)),
      IrUnwrap unwrap => On(unwrap.Value),
      // A member is read through a reference to the object (#4655), which the place of that object holds.
      IrCast cast => On(cast.Value),
      IrUnionValue part => On(part.Value),
      IrVariantValue part => On(part.Value),
      _ => []
    };
  }

}
