using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

// What may replace an array or a list in a field, and what may change the length of a list (#3927).
public sealed partial class GoKnownLengths {

  /// <summary>The fields that may be given another value and the types of the lists that may change their length, of whichever object; or all of them.</summary>
  private sealed class Changes {

    private readonly HashSet<IrField> _fields = [];
    private readonly HashSet<IrType> _lists = [];
    private bool _isAll;

    /// <summary>Whether nothing changes.</summary>
    public bool IsNone => !this._isAll && this._fields.Count == 0 && this._lists.Count == 0;

    public void All() => this._isAll = true;

    public void Field(IrField field) => this._fields.Add(field);

    public void List(IrType list) => this._lists.Add(list);

    public void Add(Changes other) {
      this._isAll |= other._isAll;
      this._fields.UnionWith(other._fields);
      this._lists.UnionWith(other._lists);
    }

    /// <summary>Whether what a place holds may be another array or list, or a list of another length.</summary>
    public bool Reach(IrField? field, IrType type) => this._isAll || (field is not null && this._fields.Contains(field)) || this._lists.Contains(type);

  }

  /// <summary>What each function may change itself, and the functions it may run.</summary>
  private readonly Dictionary<string, (Changes Own, IReadOnlyList<string> Reached)> _own = new(StringComparer.Ordinal);

  /// <summary>What each function may change, with all it may run.</summary>
  private readonly Dictionary<string, Changes> _changes = new(StringComparer.Ordinal);

  /// <summary>What the expressions of a statement may change while they are evaluated, and what a statement runs beside its blocks.</summary>
  private Changes ChangesOf(IrStmt statement) {
    var changes = this.ChangesOf(IrTree.Expressions(statement).SelectMany(IrTree.Nodes));
    if (IsOpen(statement))
      changes.All();

    return changes;
  }

  private Changes ChangesOf(IEnumerable<IrExpr> nodes) {
    var changes = new Changes();
    foreach (var node in nodes) {
      Own(node, changes);
      foreach (var name in this.Reached(node))
        changes.Add(this.ChangesOf(name));
    }

    return changes;
  }

  private Changes ChangesOf(string function) {
    if (this._changes.TryGetValue(function, out var known))
      return known;

    var changes = new Changes();
    var seen = new HashSet<string>(StringComparer.Ordinal) { function };
    var open = new Queue<string>(seen);
    while (open.TryDequeue(out var name)) {
      var (own, reached) = this.OwnOf(name);
      changes.Add(own);
      foreach (var next in reached.Where(seen.Add))
        open.Enqueue(next);
    }

    return this._changes[function] = changes;
  }

  private (Changes Own, IReadOnlyList<string> Reached) OwnOf(string name) {
    if (this._own.TryGetValue(name, out var known))
      return known;

    var own = new Changes();
    var reached = new HashSet<string>(StringComparer.Ordinal);
    if (this._functions.TryGetValue(name, out var function)) {
      foreach (var statement in Blocks(function.Body).SelectMany(block => block.Statements)) {
        if (IsOpen(statement))
          own.All();
        else if (statement is IrFieldStore store)
          own.Field(store.Field);
      }

      foreach (var node in IrTree.Nodes(function.Body)) {
        Own(node, own);
        reached.UnionWith(this.Reached(node));
      }
    } else
      own.All();

    return this._own[name] = (own, [.. reached]);
  }

  /// <summary>Whether a statement writes a place nobody names here, or runs code of a sequence, a resource or a consumer.</summary>
  private static bool IsOpen(IrStmt statement) => statement is IrRefStore or IrForEachSequence or IrYield or IrYieldFrom or IrUsing
    || (statement is IrWriteLine line && !(line.Value.Type.IsNumeric || line.Value.Type.IsString || line.Value.Type == IrType.Bool));

  /// <summary>What a node changes itself. Of a function value and a method of an interface nothing is known.</summary>
  private static void Own(IrExpr node, Changes changes) {
    switch (node) {
      case IrLambda or IrInvoke or IrBoundMethod or IrFunctionRef or IrBlockValue or IrAwait or IrAsync or IrSequence or IrCursor or IrForeignCall or IrGenericEquals or IrGenericCompare or IrMethodCall { Kind: IrMethodCallKind.Interface }:
        changes.All();
        break;
      case IrStep step:
        Written(step.Target);
        break;
      case IrRef reference:
        Written(reference.Place);
        break;
      case IrCollection operation when IrCollections.Invalidates(operation.Op) && operation.Op != IrCollectionOp.ListSet:
        changes.List(operation.Arguments[0].Type);
        break;
      // None takes any of these today; one that does may do anything with it.
      case IrIntrinsic or IrHost when IrTree.Operands(node).Any(argument => argument.Type.IsFunction || argument.Type.IsObject || argument.Type.IsList):
        changes.All();
        break;
    }

    void Written(IrExpr place) {
      for (; place is IrFieldLoad load; place = load.Target)
        changes.Field(load.Field);
    }
  }

  /// <summary>The functions of the module a node may run.</summary>
  private IEnumerable<string> Reached(IrExpr node) => node switch {
    IrCall call => IrExceptionClass.ConstructorOf(call.Function) is null ? [call.Function] : [],
    IrNew created => IrExceptionClass.IsLibrary(created.Constructor) ? [] : [created.Constructor.Function],
    IrMethodCall { Kind: IrMethodCallKind.Virtual } call => this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Where(method => ReferenceEquals(method.Root, call.Method.Root)).Select(method => method.Function),
    IrMethodCall { Kind: not IrMethodCallKind.Interface } call => [call.Method.Function],
    _ => []
  };

  /// <summary>The array or the list whose length an expression is; <see langword="null"/> for any other.</summary>
  private static IrExpr? Measured(IrExpr expression) => expression switch {
    IrArrayLength length => length.Array,
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => list,
    _ => null
  };

}
