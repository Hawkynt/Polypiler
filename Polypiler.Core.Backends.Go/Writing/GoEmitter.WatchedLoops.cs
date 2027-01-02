using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Checked loops over a list their own body changes (#4956): a variable of the loop says that it did, and the step
  // behind the change panics. A change a call makes sets no such variable, so a loop that may see one stays refused.
  private sealed partial class Writer {

    /// <summary>A loop that is told of the changes of its list.</summary>
    /// <param name="Flag">The variable that says that the list was changed.</param>
    /// <param name="Local">The variable the loop goes over, where it names one list for the whole loop.</param>
    /// <param name="List">The list as Go names it.</param>
    private sealed record Watch(GoIdent Flag, IrLocal? Local, GoExpr List);

    /// <summary>The loops to be told of each change, in the function being written.</summary>
    private readonly Dictionary<IrExpr, List<Watch>> _watches = new(ReferenceEqualityComparer.Instance);

    /// <summary>Lets the handlers of a module know the panic of such a loop.</summary>
    private void FindWatchedLoops(IrModule module) {
      var bodies = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body));
      var loops = bodies.SelectMany(IrTreeStatements).OfType<IrForEachCollection>().Where(loop => loop is { Mode: EnumerationMode.Checked, Collection.Type.IsList: true });
      if (loops.Any(loop => this.DirectChanges(loop).Count > 0 && this.MayChangeBeforeAStep(loop, true) && this.WatchedChanges(loop) is not null))
        this._unraised.Remove(GoHelpers.CollectionModified);
    }

    /// <summary>The changes the statements of a loop themselves make of lists that may be the one it goes over.</summary>
    private List<IrCollection> DirectChanges(IrForEachCollection loop) {
      var nodes = IrTree.Nodes(loop.Body).ToList();
      var type = loop.Collection.Type;
      var changes = nodes.OfType<IrCollection>().Where(operation => IrCollections.Mutates(operation.Op) && operation.Arguments[0].Type == type && !this._ownChanges.Contains(operation)).ToList();
      if (changes.Count == 0)
        return changes;

      var others = this._apart.Beside(loop);
      others.UnionWith(nodes.OfType<IrLambda>().SelectMany(lambda => IrTree.Nodes(lambda.Body)));
      return [.. changes.Where(change => !others.Contains(change))];
    }

    /// <summary>
    /// The changes a checked loop is told of, where these are all it may see; <see langword="null"/> where a call, a
    /// closure or the consumer of an iterator may change the list as well, or a change names its list by a call.
    /// </summary>
    private List<IrCollection>? WatchedChanges(IrForEachCollection loop) {
      var changes = this.DirectChanges(loop);
      return changes.Count > 0 && !IrSequences.Suspends(loop.Body) && changes.TrueForAll(NamesItsList)
        && !this.MayChangeElsewhere(loop, changes)
        ? changes
        : null;
    }

    /// <summary>Whether anything but some changes may change the list of a loop.</summary>
    private bool MayChangeElsewhere(IrForEachCollection loop, IEnumerable<IrExpr> changes) {
      bool Asks() => this.MayChange(loop.Body, loop.Collection.Type, true, true);
      var others = this._apart.Beside(loop);
      others.UnionWith(changes);
      return this.Without(others, [], Asks) && !(this._apart.Called(loop, this.Reached) is { Count: > 0 } called && !this.Without(others, called, Asks));
    }

    /// <summary>Whether a change names its list by a variable, a global or a field, which names the same one behind the change.</summary>
    private static bool NamesItsList(IrCollection change) => IsPath(change.Arguments[0]) && change.Arguments.Skip(1).All(GoProvenNull.IsQuiet);

    /// <summary>The loop itself: <c>for i, changed := 0, false; i &lt; len(*l); i = plyNextIndex(i, changed)</c>.</summary>
    private GoFor WatchedLoop(IrForEachCollection loop, IReadOnlyList<IrCollection> changes, GoExpr list, IrLocal? local) {
      var index = Name(this.Temporary());
      var watch = new Watch(Name(this.Fresh("changed")), local, list);
      foreach (var change in changes)
        if (this._watches.TryGetValue(change, out var known))
          known.Add(watch);
        else
          this._watches[change] = [watch];

      var body = this.Pass(loop);
      if (this._read.Contains(loop.Element!))
        body.Insert(0, new GoAssign([Name(this.LocalName(loop.Element!))], ":=", [this.Item(list, index)]));

      var next = this.CallHelper(GoHelpers.NextIndex, IrType.I32, index, watch.Flag);
      return new(new GoAssign([index, watch.Flag], ":=", [new GoInt(0), Name("false")]), new GoBinary(index, "<", Call(Name("len"), Items(list))), new GoAssign([index], "=", [next]), new GoBlock(body));
    }

    /// <summary>What tells the loops of a change that was made: <c>changed = true</c>, behind a test where the list may be another one.</summary>
    private IEnumerable<GoStmt> Told(IrCollection change) {
      if (!this._watches.TryGetValue(change, out var watches))
        yield break;

      var list = change.Arguments[0];
      foreach (var watch in watches) {
        var told = new GoAssign([watch.Flag], "=", [Name("true")]);
        yield return list is IrLocalRef { Local: var local } && local == watch.Local
          ? told
          : new GoIf(null, new GoBinary(this.Expression(list), "==", watch.List), new GoBlock([told]), null);
      }
    }

    /// <summary>Whether statements hold a change a loop is told of.</summary>
    private bool AreWatched(IEnumerable<IrStmt> statements) => this._watches.Count > 0 && statements.SelectMany(IrTree.Nodes).Any(this._watches.ContainsKey);

  }

}
