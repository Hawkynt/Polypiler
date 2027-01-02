using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>How a loop goes through a collection.</summary>
internal enum CppWalk {

  /// <summary>As C++ does: no step comes behind a change of what the iterators stand on.</summary>
  Plain,

  /// <summary>By position, up to the length there is at each step.</summary>
  Live,

  /// <summary>As .NET does: a step behind a change throws.</summary>
  Checked,

  /// <summary>Not at all: what its body may do to the collection cannot be told from its length.</summary>
  Refused

}

/// <summary>
/// What the body of a loop over a list, a map or a set may do to that collection (#4932, #4936). A <c>std::vector</c> has no
/// count of its changes; its length tells them as long as all of them lengthen it or all of them shorten it.
/// </summary>
internal sealed class CppWalks {

  [Flags]
  private enum Change {
    None = 0,
    Grows = 1,
    Shrinks = 2,
    Clears = 4,
    Writes = 8
  }

  private readonly IrModule _module;
  private readonly CppCalledWrites _calls;
  private readonly Dictionary<IrFunction, Places> _places = new(ReferenceEqualityComparer.Instance);

  /// <summary>Reads what the functions of a module call.</summary>
  /// <param name="module">The module as it is written.</param>
  public CppWalks(IrModule module) => (this._module, this._calls) = (module, new(module));

  /// <summary>How a loop has to go through its collection.</summary>
  /// <param name="function">The function the loop stands in.</param>
  /// <param name="loop">The loop.</param>
  public CppWalk Of(IrFunction function, IrForEachCollection loop) {
    var changes = this.BeforeAStep(function, loop, loop.Body.Statements);
    var (grows, shrinks) = ((changes & Change.Grows) != 0, (changes & (Change.Shrinks | Change.Clears)) != 0);
    if (loop.Mode == EnumerationMode.Live)
      return !grows && (changes & (loop.Collection.Type.IsList ? Change.Shrinks | Change.Clears : Change.Clears)) == 0 ? CppWalk.Plain
        : grows && !loop.Collection.Type.IsList && (changes & Change.Clears) != 0 ? CppWalk.Refused : CppWalk.Live;

    if (changes == Change.None)
      return CppWalk.Plain;

    if (loop.Collection.Type.IsList)
      return (changes & Change.Writes) != 0 || (grows && shrinks) ? CppWalk.Refused : CppWalk.Checked;

    // .NET throws for a new key alone; a clear ends the loop, and a removal leaves the entries where they are.
    return !grows ? (changes & Change.Clears) != 0 ? CppWalk.Live : CppWalk.Plain : shrinks ? CppWalk.Refused : CppWalk.Checked;
  }

  /// <summary>What statements of a body may do to the collection while another step of the loop follows.</summary>
  private Change BeforeAStep(IrFunction function, IrForEachCollection loop, IReadOnlyList<IrStmt> statements) {
    var changes = Change.None;
    for (var index = 0; index < statements.Count; ++index) {
      var statement = statements[index];
      var own = this.Of(function, loop, [statement]);
      if (own == Change.None)
        continue;

      if (Leaves([.. statements.Skip(index)]))
        break;

      changes |= statement switch {
        IrBlock block => this.BeforeAStep(function, loop, block.Statements),
        IrIf choice => this.Of(function, loop, [new IrExprStmt(choice.Condition)]) | this.BeforeAStep(function, loop, choice.Then.Statements)
          | (choice.Else is { } other ? this.BeforeAStep(function, loop, other.Statements) : Change.None),
        _ => own
      };
    }

    return changes;
  }

  /// <summary>Whether statements end the loop they stand in: the last one leaves it, and none before it goes to the next step or catches an exception.</summary>
  private static bool Leaves(IReadOnlyList<IrStmt> statements)
    => statements[^1] is IrBreak or IrReturn or IrThrow && !CppInPlace.Statements(new IrBlock(statements)).Any(statement => statement is IrContinue or IrTry);

  /// <summary>What statements and all they call may do to the collection of a loop.</summary>
  private Change Of(IrFunction function, IrForEachCollection loop, IReadOnlyList<IrStmt> statements) {
    var changes = Change.None;
    foreach (var (change, receiver) in Changes(statements.SelectMany(IrTree.Nodes), loop.Collection.Type))
      if (!this.PlacesOf(function).AreApart(receiver, loop.Collection))
        changes |= change;

    var (functions, closures) = this._calls.Runs(statements);
    foreach (var called in this._module.Functions) {
      var places = this.PlacesOf(called);
      foreach (var (change, receiver) in functions.Contains(called.Name) ? places.Changes : closures ? places.InClosures : [])
        if (receiver.Type == loop.Collection.Type && !places.IsMadeInside(receiver) && !(called == function && places.AreApart(receiver, loop.Collection)))
          changes |= change;
    }

    return changes;
  }

  private Places PlacesOf(IrFunction function) => this._places.TryGetValue(function, out var places) ? places : this._places[function] = new(function);

  private static IEnumerable<(Change Change, IrExpr Receiver)> Changes(IEnumerable<IrExpr> nodes, IrType? type) => nodes.OfType<IrCollection>()
    .Where(node => node.Arguments.Count > 0 && (type is null || node.Arguments[0].Type == type))
    .Select(node => (Of(node.Op), node.Arguments[0])).Where(each => each.Item1 != Change.None);

  private static Change Of(IrCollectionOp op) => op switch {
    IrCollectionOp.ListAdd or IrCollectionOp.ListInsert or IrCollectionOp.MapPut or IrCollectionOp.MapAdd or IrCollectionOp.MapTryAdd or IrCollectionOp.SetAdd => Change.Grows,
    IrCollectionOp.ListRemoveAt or IrCollectionOp.ListRemoveLast or IrCollectionOp.MapRemove or IrCollectionOp.SetRemove => Change.Shrinks,
    IrCollectionOp.ListClear or IrCollectionOp.MapClear or IrCollectionOp.SetClear => Change.Clears,
    IrCollectionOp.ListSet => Change.Writes,
    _ => Change.None
  };

  /// <summary>The variables of a function that only hold collections made where they are given to them.</summary>
  private sealed class Places {

    private readonly HashSet<IrLocal> _own = [];
    private readonly HashSet<IrLocal> _given = [];
    private readonly HashSet<IrLocal> _leaving = [];
    private readonly HashSet<IrLocal> _captured;
    private readonly HashSet<IrLocal> _parameters;

    public Places(IrFunction function) {
      this._captured = CppInPlace.Captured(function.Body);
      this._parameters = [.. function.Parameters];
      var nodes = IrTree.Nodes(function.Body).ToList();
      this.Changes = [.. CppWalks.Changes(nodes, null)];
      this.InClosures = [.. CppWalks.Changes(CppInPlace.Closures(function.Body).SelectMany(lambda => IrTree.Nodes(lambda.Body)), null)];
      var statements = CppInPlace.Statements(function.Body).Concat(CppInPlace.Closures(function.Body).SelectMany(lambda => CppInPlace.Statements(lambda.Body))).ToList();
      foreach (var statement in statements)
        switch (statement) {
          case IrDeclare { Local: var local, Initializer: var value }:
            (value is null || IsNew(value) ? this._own : this._given).Add(local);
            break;
          case IrAssign { Local: var local, Value: var value } when !IsNew(value):
            this._given.Add(local);
            break;
          case IrAssign { Local: var local }:
            this._parameters.Remove(local);
            break;
        }

      foreach (var reference in nodes.OfType<IrRef>().Select(reference => reference.Place).OfType<IrLocalRef>())
        this._given.Add(reference.Local);
      // What a variable holds has another name where it is anything but what an operation works on.
      var worked = nodes.OfType<IrCollection>().Where(node => node.Arguments.Count > 0).Select(node => node.Arguments[0]).Concat(statements.OfType<IrForEachCollection>().Select(loop => loop.Collection))
        .ToHashSet<IrExpr>(ReferenceEqualityComparer.Instance);
      this._leaving.UnionWith(nodes.OfType<IrLocalRef>().Where(read => !worked.Contains(read)).Select(read => read.Local));
      this._parameters.ExceptWith(this._given);
      this._own.ExceptWith(this._given);
    }

    /// <summary>What the function does to collections.</summary>
    public IReadOnlyList<(Change Change, IrExpr Receiver)> Changes { get; }

    /// <summary>What the closures of the function do to collections.</summary>
    public IReadOnlyList<(Change Change, IrExpr Receiver)> InClosures { get; }

    /// <summary>Whether a collection was made by the call that changes it.</summary>
    public bool IsMadeInside(IrExpr receiver) => receiver is IrLocalRef { Local: var local } && this._own.Contains(local) && !this._captured.Contains(local);

    /// <summary>Whether two places of the function never hold one collection.</summary>
    public bool AreApart(IrExpr first, IrExpr second) {
      var (one, other) = ((first as IrLocalRef)?.Local, (second as IrLocalRef)?.Local);
      return one != other && (this.IsAlone(one) || this.IsAlone(other) || (this.IsOwn(one) && this.IsOwnOrGiven(other)) || (this.IsOwn(other) && this.IsOwnOrGiven(one)));
    }

    /// <summary>Whether an expression makes a collection.</summary>
    private static bool IsNew(IrExpr value)
      => value is IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray or IrCollectionOp.MapNew or IrCollectionOp.SetNew };

    private bool IsOwn(IrLocal? local) => local is not null && this._own.Contains(local);

    /// <summary>Whether a variable only holds collections made here, or only the one the function was called with.</summary>
    private bool IsOwnOrGiven(IrLocal? local) => this.IsOwn(local) || (local is not null && this._parameters.Contains(local));

    /// <summary>Whether a variable holds the only name of what it holds.</summary>
    private bool IsAlone(IrLocal? local) => this.IsOwn(local) && !this._leaving.Contains(local!);

  }

}
