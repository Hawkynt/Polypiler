using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

/// <summary>
/// The places an expression may write (#3021), finer than the effect summaries of the module, which take a read of a list,
/// a view and a virtual call for a write of every place: a list operation writes the elements of lists, a virtual call what
/// any method of its name writes, and an array a function made itself is none a caller has read. A function value of unknown
/// origin, a sequence, an async value and foreign code still write everything.
/// </summary>
internal sealed class PerlWrites {

  /// <summary>Every place at once: what a reference names may be any.</summary>
  private static readonly IrPlace _anything = new(IrPlaceKind.Referent, "*");

  /// <summary>The elements of every list.</summary>
  private static readonly IrPlace _lists = new(IrPlaceKind.Elements, "list");

  /// <summary>The entries of every map and set, which no operand is an alias of.</summary>
  private static readonly IrPlace _entries = new(IrPlaceKind.Elements, "entries");

  private readonly Dictionary<string, IrFunction> _functions;
  private readonly ILookup<string, IrMethod> _methods;
  private readonly IrEffectTable _effects;
  private readonly Dictionary<string, HashSet<IrPlace>> _written = new(StringComparer.Ordinal);
  private readonly Dictionary<IrExpr, HashSet<IrPlace>> _known = new(ReferenceEqualityComparer.Instance);

  /// <summary>The locals a closure writes or a function passes by reference, which a call of a function value may write.</summary>
  private readonly HashSet<IrLocal> _shared = new(ReferenceEqualityComparer.Instance);

  public PerlWrites(IrModule module) {
    this._effects = IrEffectQuery.Of(module);
    this._functions = module.Functions.GroupBy(function => function.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    this._methods = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods)
      .SelectMany(method => method.Implements.Select(implemented => implemented.Name).Append(method.Name).Distinct().Select(name => (name, method)))
      .ToLookup(entry => entry.name, entry => entry.method, StringComparer.Ordinal);

    foreach (var function in this._functions.Values) {
      this._written[function.Name] = this.Own(function);
      foreach (var node in IrTree.Nodes(function.Body))
        if (node is IrLambda lambda)
          this._shared.UnionWith(IrBodies.Writes(lambda.Body).Keys.Intersect(lambda.Captures));
        else if (node is IrRef reference && IrReferences.Root(reference.Place) is { } passed)
          this._shared.Add(passed);
    }

    // What a function calls is joined with its own writes until none changes.
    var calls = this._functions.Values.Select(function => (Written: this._written[function.Name], Called: IrTree.Nodes(function.Body).SelectMany(this.Called).ToHashSet(StringComparer.Ordinal))).ToList();
    for (var changed = true; changed;) {
      changed = false;
      foreach (var (written, called) in calls)
        foreach (var name in called) {
          var before = written.Count;
          written.UnionWith(this._written[name]);
          changed |= written.Count != before;
        }
    }
  }

  /// <summary>
  /// Whether evaluating an expression may write the place another one reads, or a variable on the way to it: an array, a list, an
  /// object or the pair of a union that is replaced is freed with what it held.
  /// </summary>
  /// <param name="later">The expression evaluated after the read.</param>
  /// <param name="read">A variable, a global, an element, a field, the payload of a union or a read through a reference.</param>
  public bool MayWrite(IrExpr later, IrExpr read) {
    var written = this.Of(later);
    if (written.Count == 0)
      return false;

    // A field of a struct is part of where the struct is.
    var place = read;
    while (place is IrFieldLoad { Target.Type.IsObject: false } part)
      place = part.Target;

    return Writes(place) || (Holder(place) is { } holder && this.MayWrite(later, holder));

    bool Writes(IrExpr named) => named switch {
      IrLocalRef { Local: var local } => written.Contains(Place(named)!) || (this._shared.Contains(local) && written.Any(IsReferent)),
      IrArrayLoad { Array: IrConstRef } => false,
      // What a parameter passed by reference names may be any place but a variable of this function.
      IrRefLoad => true,
      _ => Place(named) is { } at && (written.Contains(at) || written.Any(IsReferent))
    };
  }

  /// <summary>What holds the place an expression reads.</summary>
  private static IrExpr? Holder(IrExpr read) => read switch {
    IrArrayLoad load => load.Array,
    IrFieldLoad load => load.Target,
    IrUnionValue payload => payload.Value,
    IrCollection { Op: IrCollectionOp.ListGet } element => element.Arguments[0],
    _ => null
  };

  private static bool IsReferent(IrPlace place) => place.Kind == IrPlaceKind.Referent;

  /// <summary>Whether evaluating an expression may write anything, the console and the files among it, so that its place in the order counts.</summary>
  /// <param name="expression">The expression.</param>
  public bool MayWrite(IrExpr expression) => this.Of(expression).Count > 0;

  /// <summary>The places an expression may write, its operands' among them; the bodies of its closures do not run.</summary>
  private HashSet<IrPlace> Of(IrExpr expression) {
    if (this._known.TryGetValue(expression, out var known))
      return known;

    var written = new HashSet<IrPlace>();
    // A reference binds a place; what is evaluated to find it are the operands of the place.
    foreach (var operand in expression is IrRef reference ? IrTree.Operands(reference.Place) : IrTree.Operands(expression))
      written.UnionWith(this.Of(operand));

    written.UnionWith(this.Node(expression));
    foreach (var called in this.Called(expression))
      written.UnionWith(this._written[called]);

    return this._known[expression] = written;
  }

  /// <summary>What a function writes itself, its calls aside and its closures included.</summary>
  private HashSet<IrPlace> Own(IrFunction function) {
    var made = Made(function);
    var written = IrTree.Nodes(function.Body).SelectMany(this.Node).ToHashSet();
    foreach (var statement in IrClosures.Within(function.Body))
      switch (statement) {
        case IrStore store when !IsMade(store.Array):
          written.Add(Elements(store.Array.Type));
          break;
        case IrFieldStore store when Place(new IrFieldLoad(store.Target, store.Field)) is { } place:
          written.Add(place);
          break;
        case IrGlobalAssign assign:
          written.Add(new(IrPlaceKind.Global, assign.Global.Name));
          break;
        case IrWriteLine:
          written.UnionWith(IrHostEffects.ConsoleOutput.Writes);
          break;
        // The next element of a sequence and the end of a resource are code of the program.
        case IrForEachSequence or IrYieldFrom or IrUsing or IrMonitor:
          written.Add(_anything);
          break;
      }

    written.RemoveWhere(place => place.Kind == IrPlaceKind.Local);
    return written;

    bool IsMade(IrExpr array) => array is IrLocalRef { Local: var local } && made.Contains(local);
  }

  /// <summary>The variables that only ever hold an array the function made: no caller has read an element of it.</summary>
  private static HashSet<IrLocal> Made(IrFunction function) {
    var (made, other) = (new HashSet<IrLocal>(ReferenceEqualityComparer.Instance), new HashSet<IrLocal>(ReferenceEqualityComparer.Instance));
    foreach (var statement in IrClosures.Within(function.Body))
      if (statement is IrDeclare { Initializer: { } first } declare)
        (IsNew(first) ? made : other).Add(declare.Local);
      else if (statement is IrAssign assign)
        (IsNew(assign.Value) ? made : other).Add(assign.Local);

    foreach (var node in IrTree.Nodes(function.Body))
      if (node is IrBind bind)
        other.Add(bind.Local);
      else if (node is IrRef reference && IrReferences.Root(reference.Place) is { } passed)
        other.Add(passed);

    made.ExceptWith(other);
    return made;
  }

  private static bool IsNew(IrExpr value) => value is IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCollection { Op: IrCollectionOp.ListCopyToArray };

  /// <summary>The functions of the module one node runs: the one it calls, or every method a virtual call may select.</summary>
  private IEnumerable<string> Called(IrExpr node) => node switch {
    IrCall call => this.Known(call.Function),
    IrNew { Type.ClassType.IsLibrary: false } creation => this.Known(creation.Constructor.Function),
    IrMethodCall { Kind: IrMethodCallKind.Direct or IrMethodCallKind.Base } call => this.Known(call.Method.Function),
    IrMethodCall call => this._methods[call.Method.Name].Append(call.Method).SelectMany(method => this.Known(method.Function)),
    _ => []
  };

  private IEnumerable<string> Known(string name) => this._functions.ContainsKey(name) ? [name] : [];

  /// <summary>What one node writes itself, its operands and the functions it calls aside.</summary>
  private IEnumerable<IrPlace> Node(IrExpr node) {
    switch (node) {
      case IrStep step:
        return Written(step.Target);
      case IrBind bind:
        return [new(IrPlaceKind.Local, bind.Local.Name)];
      case IrCall call when call.Arguments.Any(argument => argument is IrRef):
        return call.Arguments.OfType<IrRef>().Where(reference => this.IsWritten(call, reference)).SelectMany(reference => Written(reference.Place));
      case IrCollection { Op: IrCollectionOp.ListSet or IrCollectionOp.ListAdd or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListRemoveLast or IrCollectionOp.ListClear }:
        return [_lists];
      case IrCollection collection when IrCollections.Mutates(collection.Op):
        return [_entries];
      case IrIntrinsic intrinsic when intrinsic.Type.Representation == IrType.Void || intrinsic.Op == IrIntrinsicOp.ViewTryCopy || IrStreams.Touches(intrinsic):
        return intrinsic.Arguments.Any(argument => argument.Type.IsFunction) ? [_anything]
          : intrinsic.Arguments.Where(argument => argument.Type.IsArray || argument.Type.IsView || argument.Type.IsMemory || argument.Type.IsPointer).Select(argument => Elements(argument.Type));
      case IrHost host when IrHostEffects.Of(host) is { WritesAnything: true } effects:
        return effects.WritesEverything ? [_anything] : effects.Writes;
      case IrInvoke or IrSequence or IrCursor or IrAwait or IrAsync or IrForeignCall or IrBlockValue:
        return [_anything];
      default:
        return [];
    }
  }

  /// <summary>Whether a call may write the place it passes by reference: the function says what it does with its parameter.</summary>
  private bool IsWritten(IrCall call, IrRef passed) {
    var effects = this._effects.Function(call.Function);
    return effects.WritesEverything || !this._functions.TryGetValue(call.Function, out var function)
      || call.Arguments.Select((argument, index) => (argument, index)).Any(entry => ReferenceEquals(entry.argument, passed) && effects.Writes.Contains(new(IrPlaceKind.Referent, function.Parameters[entry.index].Name)));
  }

  /// <summary>The place a write of an expression goes to; every place where the expression is none this analysis names.</summary>
  private static IEnumerable<IrPlace> Written(IrExpr place) => [Place(place) ?? _anything];

  /// <summary>The place an expression names, a field of a struct as the place the struct is in.</summary>
  private static IrPlace? Place(IrExpr place) => place switch {
    IrLocalRef reference => new(IrPlaceKind.Local, reference.Local.Name),
    IrGlobalRef reference => new(IrPlaceKind.Global, reference.Global.Name),
    IrArrayLoad load => Elements(load.Array.Type),
    IrFieldLoad { Target.Type.IsObject: true } load => new(IrPlaceKind.Field, load.Field.Name),
    IrFieldLoad load => Place(load.Target),
    IrCollection { Op: IrCollectionOp.ListGet } => _lists,
    IrRefLoad load => new(IrPlaceKind.Referent, load.Reference.Name),
    _ => null
  };

  /// <summary>The elements of every array, view or pointer of one element type; those that are references together, as an array of a class may be one of a class below it.</summary>
  private static IrPlace Elements(IrType sequence)
    => new(IrPlaceKind.Elements, sequence.Element is { } element && (element.IsNumeric || element == IrType.Bool || element.IsString) ? element.ToString() : "reference");

}
