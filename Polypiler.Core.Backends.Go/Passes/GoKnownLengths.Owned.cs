using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

// The lists a function makes itself and nobody else can name before it returns (#4154).
public sealed partial class GoKnownLengths {

  /// <summary>
  /// Which variables of a module hold a list of their own. What such a list grows by changes no other, and what runs
  /// elsewhere never changes it. None of it depends on what is known of lengths.
  /// </summary>
  private sealed class OwnedLists(IReadOnlyDictionary<string, IrFunction> functions) {

    private static readonly HashSet<IrLocal> _none = [];

    private readonly Dictionary<string, HashSet<IrLocal>> _owned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _fresh = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<IrLocal>> _escaping = new(StringComparer.Ordinal);

    /// <summary>The variables of a function that only ever hold a list it has made, which it only hands to the one it returns to.</summary>
    public HashSet<IrLocal> Of(IrFunction function) {
      if (this._owned.TryGetValue(function.Name, out var known))
        return known;

      // While it is found: a function that calls itself owns nothing it is given.
      this._owned[function.Name] = _none;
      var escaping = this.Escaping(function);
      var given = Blocks(function.Body).SelectMany(block => block.Statements).Select(statement => statement switch {
        IrDeclare declaration => (declaration.Local, Value: declaration.Initializer),
        IrAssign assignment => (assignment.Local, assignment.Value),
        _ => default
      }).Where(pair => pair.Local is { Type.IsList: true }).ToLookup(pair => pair.Local, pair => pair.Value);
      return this._owned[function.Name] = [.. given.Where(group => !escaping.Contains(group.Key) && !function.Parameters.Contains(group.Key) && group.All(value => value is not null && this.IsFresh(value))).Select(group => group.Key)];
    }

    /// <summary>Whether an expression makes a list.</summary>
    private bool IsFresh(IrExpr value) => value switch {
      IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListFromArray or IrCollectionOp.ListOf } => true,
      IrConditional choice => this.IsFresh(choice.WhenTrue) && this.IsFresh(choice.WhenFalse),
      IrCall call => this.GivesFresh(call.Function),
      IrMethodCall { Kind: IrMethodCallKind.Direct } call => this.GivesFresh(call.Method.Function),
      _ => false
    };

    /// <summary>Whether every list a function returns is one it has made.</summary>
    private bool GivesFresh(string name) {
      if (this._fresh.TryGetValue(name, out var known))
        return known;

      this._fresh[name] = false;
      if (!functions.TryGetValue(name, out var function) || !function.ReturnType.IsList || IrTree.Nodes(function.Body).Any(node => node is IrBlockValue))
        return false;

      var owned = this.Of(function);
      return this._fresh[name] = Blocks(function.Body).SelectMany(block => block.Statements).OfType<IrReturn>().All(result => result.Value is { } value && (value is IrLocalRef read ? owned.Contains(read.Local) : this.IsFresh(value)));
    }

    /// <summary>The variables of a function whose list may get another name before it returns, or that anything but an assignment gives a value.</summary>
    private HashSet<IrLocal> Escaping(IrFunction function) {
      if (this._escaping.TryGetValue(function.Name, out var known))
        return known;

      var lists = function.Parameters.Concat(function.Locals).Where(local => local.Type.IsList).ToHashSet();
      this._escaping[function.Name] = lists;
      // The statements of a block value stand in no block that is looked through here.
      if (IrTree.Nodes(function.Body).Any(node => node is IrBlockValue))
        return lists;

      var escaping = OtherwiseGiven(function);
      foreach (var statement in Blocks(function.Body).SelectMany(block => block.Statements).Where(statement => statement is not (IrReturn or IrBlock)))
        escaping.UnionWith(IrTree.Expressions(statement).OfType<IrLocalRef>().Select(read => read.Local));

      foreach (var node in IrTree.Nodes(function.Body)) {
        var operands = IrTree.Operands(node);
        for (var index = 0; index < operands.Count; ++index)
          if (operands[index] is IrLocalRef { Type.IsList: true } read && !this.OnlyLooks(node, index))
            escaping.Add(read.Local);
      }

      return this._escaping[function.Name] = escaping;
    }

    /// <summary>Whether an expression gives an operand, a list, no other name.</summary>
    private bool OnlyLooks(IrExpr node, int operand) => node switch {
      IrCollection => operand == 0,
      IrIsNull or IrReferenceEquals => true,
      IrCall call => this.Borrows(call.Function, operand),
      IrMethodCall { Kind: IrMethodCallKind.Direct } call => this.Borrows(call.Method.Function, operand),
      _ => false
    };

    /// <summary>Whether a function has a list it is given only while it runs.</summary>
    private bool Borrows(string name, int parameter)
      => functions.TryGetValue(name, out var function) && parameter < function.Parameters.Count && function.Parameters[parameter] is var local && !this.Escaping(function).Contains(local)
        && !Blocks(function.Body).SelectMany(block => block.Statements).Any(statement => statement is IrReturn { Value: IrLocalRef read } && read.Local == local);

  }

  /// <summary>The variables of a function a closure captures or anything but an assignment gives a value.</summary>
  private static HashSet<IrLocal> OtherwiseGiven(IrFunction function) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    return [
      .. nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures),
      .. nodes.OfType<IrBind>().Select(bind => bind.Local),
      .. Blocks(function.Body).SelectMany(block => block.Statements).SelectMany(statement => statement switch {
        IrForEachCollection loop => [loop.Element, loop.Value],
        IrForEachSequence loop => [loop.Element],
        IrUsing scope => [scope.Resource],
        IrTry attempt => attempt.Catches.Select(clause => clause.Local),
        _ => (IrLocal?[])[]
      }).OfType<IrLocal>()
    ];
  }

}
