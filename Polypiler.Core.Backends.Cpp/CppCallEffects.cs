using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The places a call may give another value (#3751), asked where the effect summaries of the module take a function for
/// one that writes every place, as they do for a list operation and a virtual call. Everything the call may run is
/// looked through: a list, map or set operation writes the elements of its container, a virtual call what every method
/// of its slot writes. A function value of unknown origin, a sequence, a span and foreign code still write everything.
/// </summary>
internal sealed class CppCallEffects(IrModule module, IrEffectTable effects, IReadOnlyDictionary<string, IrFunction> functions, IReadOnlyList<(string First, string Second)> slots) {

  private readonly CppCalledWrites _calls = new(module);
  private readonly Dictionary<string, HashSet<IrPlace>?> _own = new(StringComparer.Ordinal);
  private readonly Dictionary<string, IReadOnlySet<IrPlace>?> _all = new(StringComparer.Ordinal);

  /// <summary>
  /// The places a call may write, its own variables aside, and what a parameter it takes by reference names as that
  /// parameter; <see langword="null"/> where it may write every place.
  /// </summary>
  /// <param name="called">The function called, or a method of the slot called.</param>
  public IReadOnlySet<IrPlace>? Writes(string called) {
    if (!this._all.TryGetValue(called, out var writes))
      this._all[called] = writes = this.Find(called);
    return writes;
  }

  /// <summary>
  /// The places a statement may write, itself and in what it calls, variables aside (#4497); <see langword="null"/> where
  /// it may write every place.
  /// </summary>
  /// <param name="statement">The statement.</param>
  public IReadOnlySet<IrPlace>? Writes(IrStmt statement) {
    var body = new IrBlock([statement]);
    if (this._calls.Reached(body.Statements) is not { } reached || this.Own(body) is not { } writes)
      return null;

    foreach (var name in reached)
      if (functions.TryGetValue(name, out var function)) {
        if (this.Own(function) is not { } own)
          return null;

        writes.UnionWith(own);
      }

    return writes;
  }

  private HashSet<IrPlace>? Find(string called) {
    var run = this.Slot(called);
    // The parameters of another method of the slot have other names, by which the caller cannot tell what they are bound to.
    if (run.Any(name => name != called && functions.TryGetValue(name, out var method) && method.Parameters.Any(parameter => parameter.IsReference)))
      return null;

    foreach (var name in run.ToList()) {
      if (!functions.TryGetValue(name, out var function))
        continue;
      if (this._calls.Reached(function.Body.Statements) is not { } reached)
        return null;

      run.UnionWith(reached);
    }

    var writes = new HashSet<IrPlace>();
    foreach (var name in run)
      if (functions.TryGetValue(name, out var function)) {
        if (this.Own(function) is not { } own)
          return null;

        writes.UnionWith(own);
      }

    if (functions.TryGetValue(called, out var first))
      writes.UnionWith(first.Parameters.Where(parameter => parameter.IsReference && parameter.Mode != IrLocalMode.In).Select(parameter => new IrPlace(IrPlaceKind.Referent, parameter.Name)));
    return writes;
  }

  /// <summary>A function and every method a call of it may run instead: the slots it is in, by a class or by an interface.</summary>
  private HashSet<string> Slot(string called) {
    var found = new HashSet<string>(StringComparer.Ordinal) { called };
    for (var count = 0; count != found.Count;) {
      count = found.Count;
      foreach (var (first, second) in slots)
        if (found.Contains(first) || found.Contains(second)) {
          found.Add(first);
          found.Add(second);
        }
    }

    return found;
  }

  /// <summary>What the statements of a function and of the lambdas in it write, what they call aside.</summary>
  private HashSet<IrPlace>? Own(IrFunction function) {
    if (!this._own.TryGetValue(function.Name, out var own))
      this._own[function.Name] = own = function.IsAsync ? null : this.Own(function.Body);
    return own;
  }

  private HashSet<IrPlace>? Own(IrBlock body) {
    var writes = new HashSet<IrPlace>();
    foreach (var statement in CppInPlace.Statements(body).Concat(CppInPlace.Closures(body).SelectMany(lambda => CppInPlace.Statements(lambda.Body))))
      switch (statement) {
        case IrGlobalAssign assign:
          writes.Add(new(IrPlaceKind.Global, assign.Global.Name));
          break;
        case IrStore store:
          writes.Add(Elements(store.Array));
          break;
        case IrFieldStore store when Written(new IrFieldLoad(store.Target, store.Field)) is { } place:
          writes.Add(place);
          break;
        // The text conversion of an object is code of the program.
        case IrWriteLine { Value.Type: var type } when !type.IsNumeric && !type.IsString && type != IrType.Bool:
          return null;
      }

    foreach (var node in IrTree.Nodes(body))
      switch (node) {
        // What they run is looked through by itself; one the module does not have may do anything.
        case IrCall call:
          if (!functions.ContainsKey(call.Function))
            return null;
          break;
        case IrNew or IrMethodCall or IrInvoke:
          break;
        // Nobody writes through a view that only reads.
        case IrIntrinsic operation when CppReadViews.OnlyReads(operation):
          break;
        // A fill writes the elements a loop over them would.
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear, Arguments: [var filled, ..] }:
          writes.Add(Elements(filled));
          break;
        // A place counts as written where a reference to it is made, whoever writes through it.
        case IrRef reference:
          if (Written(reference.Place) is { } bound)
            writes.Add(bound);
          break;
        case IrCollection operation:
          if (!IsRead(operation.Op))
            writes.Add(Elements(operation.Arguments[0]));
          break;
        default:
          var summary = effects.Node(node);
          if (summary.WritesEverything)
            return null;

          writes.UnionWith(summary.Writes.Where(place => place.Kind != IrPlaceKind.Local));
          break;
      }

    return writes;
  }

  /// <summary>The place a write changes: a field of a struct is part of where the struct is. A variable is the function's own, and a reference is bound to a place that counts where it is bound.</summary>
  private static IrPlace? Written(IrExpr place) => place switch {
    IrGlobalRef { Global: var global } => new(IrPlaceKind.Global, global.Name),
    IrArrayLoad load => Elements(load.Array),
    IrCollection load => Elements(load.Arguments[0]),
    IrFieldLoad { Target.Type.IsObject: true } load => new(IrPlaceKind.Field, load.Field.Name),
    IrFieldLoad load => Written(load.Target),
    _ => null
  };

  private static IrPlace Elements(IrExpr container) => new(IrPlaceKind.Elements, container.Type.Element!.ToString());

  /// <summary>Whether an operation leaves the elements of the containers there are where they stand.</summary>
  /// <param name="operation">The operation.</param>
  public static bool IsRead(IrCollectionOp operation) => operation is IrCollectionOp.ListNew or IrCollectionOp.ListCount or IrCollectionOp.ListGet
    or IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict or IrCollectionOp.ListIncludesSameValueZero
    or IrCollectionOp.ListCopyToArray or IrCollectionOp.ListFromArray or IrCollectionOp.ListOf
    or IrCollectionOp.MapNew or IrCollectionOp.MapCount or IrCollectionOp.MapGet or IrCollectionOp.MapTryGet or IrCollectionOp.MapContainsKey
    or IrCollectionOp.SetNew or IrCollectionOp.SetCount or IrCollectionOp.SetContains;

}
