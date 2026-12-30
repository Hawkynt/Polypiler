using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The appends to lists nothing but one variable can reach yet (#3107): the list was made by the
/// declaration of the variable, and until the append the variable stood for nothing but operations on the
/// list. No call can read such a list, and after a panic nobody does, so when it gets its elements cannot be seen.
/// The changes of such a list, map or set alike, are none of a collection a loop goes over (#4457).
/// </summary>
internal static class GoPrivateLists {

  /// <summary>The appends of a function to private lists, by reference.</summary>
  /// <param name="function">The function.</param>
  public static HashSet<IrStmt> Appends(IrFunction function) {
    var found = new HashSet<IrStmt>(ReferenceEqualityComparer.Instance);
    Visit(function.Body, found);
    return found;
  }

  /// <summary>
  /// The operations of a function, and of the closures in it, that change a list, a map or a set nothing but its variable
  /// can reach yet, by reference. The declaration of the variable made it, or an assignment (#4479) to one no closure
  /// captures and that is no parameter by reference: a call might give such a variable another collection in between.
  /// </summary>
  /// <param name="function">The function.</param>
  /// <param name="found">Receives them.</param>
  public static void Changes(IrFunction function, HashSet<IrExpr> found) {
    var closures = IrTree.Nodes(function.Body).OfType<IrLambda>().ToList();
    HashSet<IrLocal> shared = [
      .. function.Parameters.Concat(closures.SelectMany(closure => closure.Parameters)).Where(parameter => parameter.IsReference),
      .. closures.SelectMany(closure => closure.Captures)
    ];
    Changes(function.Body, shared, found);
  }

  private static void Changes(IrBlock block, HashSet<IrLocal> shared, HashSet<IrExpr> found) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var statement = block.Statements[index];
      if (Makes(statement, shared) is { } own)
        Follow(block.Statements.Skip(index + 1), own, shared, found);

      foreach (var inner in Blocks(statement).Concat(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>().Select(lambda => lambda.Body)))
        Changes(inner, shared, found);
    }
  }

  /// <summary>Adds the operations on a collection a variable got, and on the variables it is handed on to, up to the first statement that uses one of them for anything else.</summary>
  private static void Follow(IEnumerable<IrStmt> statements, IrLocal own, HashSet<IrLocal> shared, HashSet<IrExpr> found) {
    HashSet<IrLocal> holders = [own];
    foreach (var next in statements)
      if (Handed(next) is var (from, to) && holders.Contains(from) && (next is IrDeclare || !shared.Contains(to))) {
        holders.Add(to);
      } else {
        if (holders.Any(holder => Exposes(next, holder)))
          return;

        found.UnionWith(Operations(new([next]), holders.Contains));
      }
  }

  /// <summary>The variable a statement reads and the one it gives the value to, where it does nothing else.</summary>
  private static (IrLocal From, IrLocal To)? Handed(IrStmt statement) => statement switch {
    IrDeclare { Local: var declared, Initializer: IrLocalRef { Local: var from } } => (from, declared),
    IrAssign { Local: var assigned, Value: IrLocalRef { Local: var from } } => (from, assigned),
    _ => null
  };

  /// <summary>
  /// Adds the statements of a block that hand a collection on the block made, and whose first variable nothing uses
  /// behind them: <c>l = new List&lt;int&gt; { 1, 2 }</c> fills a temporary first.
  /// </summary>
  private static void Moves(IrBlock block, HashSet<IrStmt> found) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      if (block.Statements[index] is IrDeclare { Local: var own, Initializer: var value } && IsMade(value)) {
        var rest = block.Statements.Skip(index + 1).SkipWhile(next => !Exposes(next, own)).ToList();
        if (rest.Count > 0 && Handed(rest[0]) is var (from, _) && from == own && !rest.Skip(1).SelectMany(IrTree.Nodes).Any(node => node is IrLocalRef { Local: var used } && used == own))
          found.Add(rest[0]);
      }

      foreach (var inner in Blocks(block.Statements[index]))
        Moves(inner, found);
    }
  }

  /// <summary>The variable a statement gives a collection made on the spot; <see langword="null"/> where it gives none.</summary>
  private static IrLocal? Makes(IrStmt statement, HashSet<IrLocal> shared) => statement switch {
    IrDeclare { Local: var declared, Initializer: var value } when IsMade(value) => declared,
    IrAssign { Local: var assigned, Value: var value } when IsMade(value) && !shared.Contains(assigned) => assigned,
    _ => null
  };

  /// <summary>
  /// What the variables of a function, and of the closures in it, hold (#4465). One that only ever gets collections made
  /// on the spot, and that no call gets by reference, holds none a parameter came with and none another such variable holds.
  /// </summary>
  /// <param name="Given">The parameters nothing writes and no closure captures: they hold what the caller gave.</param>
  /// <param name="Made">Those that only ever get collections made on the spot, and that no closure captures.</param>
  /// <param name="AllMade">These, and those closures share.</param>
  internal readonly record struct Variables(HashSet<IrLocal> Given, HashSet<IrLocal> Made, HashSet<IrLocal> AllMade);

  /// <summary>What the variables of a function hold.</summary>
  /// <param name="function">The function.</param>
  public static Variables Of(IrFunction function) {
    // A variable is its name and its type: one that is something else in another block is none of them there either.
    var closures = IrTree.Nodes(function.Body).OfType<IrLambda>().ToList();
    List<IrLocal> parameters = [.. function.Parameters, .. closures.SelectMany(closure => closure.Parameters)];
    var captured = closures.SelectMany(closure => closure.Captures).ToHashSet();
    var (made, others) = (new HashSet<IrLocal>(), parameters.Where(parameter => parameter.IsReference).ToHashSet());
    foreach (var body in closures.Select(closure => closure.Body).Prepend(function.Body))
      Values(body, made, others);

    var all = made.Except(others.Concat(parameters)).ToHashSet();
    return new(parameters.Except(others.Concat(made).Concat(captured)).ToHashSet(), all.Except(captured).ToHashSet(), all);
  }

  /// <summary>Adds the variables a body makes a collection for, and to <paramref name="others"/> those that get or may get anything else.</summary>
  private static void Values(IrBlock body, HashSet<IrLocal> made, HashSet<IrLocal> others) {
    var moves = new HashSet<IrStmt>(ReferenceEqualityComparer.Instance);
    Moves(body, moves);
    foreach (var statement in GoProvenNull.Statements(body))
      switch (statement) {
        case IrDeclare { Local: var declared, Initializer: var initializer }:
          (IsMade(initializer) || moves.Contains(statement) ? made : others).Add(declared);
          break;
        case IrAssign { Local: var assigned, Value: var value }:
          (IsMade(value) || moves.Contains(statement) ? made : others).Add(assigned);
          break;
        case IrForEachCollection loop:
          others.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrForEachSequence loop:
          others.Add(loop.Element);
          break;
      }

    foreach (var node in IrTree.Nodes(body))
      if (node is IrBind bind)
        others.Add(bind.Local);
      else if (node is IrRef { Place: var place } && IrReferences.Root(place) is { } passed)
        others.Add(passed);
  }

  /// <summary>Whether a value is a collection made on the spot.</summary>
  /// <param name="value">The value, if there is one.</param>
  public static bool IsMade(IrExpr? value) => value is IrCollection { Op: var made } && IrCollections.Constructs(made);

  /// <summary>The operations of a block on the collections of variables.</summary>
  /// <param name="block">The block.</param>
  /// <param name="isOne">Whether a variable is one of them.</param>
  public static IEnumerable<IrExpr> Operations(IrBlock block, Func<IrLocal, bool> isOne)
    => IrTree.Nodes(block).Where(node => node is IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [IrLocalRef { Local: var held }, ..] } && isOne(held));

  private static void Visit(IrBlock block, HashSet<IrStmt> found) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var statement = block.Statements[index];
      if (statement is IrDeclare { Local: var list, Initializer: { } made } && GoNullness.IsMadeList(made))
        foreach (var next in block.Statements.Skip(index + 1).TakeWhile(next => !Exposes(next, list)))
          Collect(next, list, found);

      foreach (var inner in Blocks(statement))
        Visit(inner, found);
    }
  }

  /// <summary>Adds the appends to a list within a statement; those a <c>try</c> stands around are left out, since its handlers may read the list after a panic.</summary>
  private static void Collect(IrStmt statement, IrLocal list, HashSet<IrStmt> found) {
    if (Appended(statement) is { List: IrLocalRef { Local: var appended } } && appended == list)
      found.Add(statement);

    if (statement is not IrTry)
      foreach (var inner in Blocks(statement).SelectMany(block => block.Statements))
        Collect(inner, list, found);
  }

  /// <summary>The list and the value of an append; <see langword="null"/> for any other statement.</summary>
  public static (IrExpr List, IrExpr Value)? Appended(IrStmt statement)
    => statement is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var list, var value] } } ? (list, value) : null;

  /// <summary>Whether a statement uses a variable for anything but operations on the collection it holds, or gives it another value.</summary>
  private static bool Exposes(IrStmt statement, IrLocal list) {
    var uses = 0;
    foreach (var node in IrTree.Nodes(statement))
      switch (node) {
        case IrLocalRef { Local: var used } when used == list:
          ++uses;
          break;
        // The first element of a list made of its elements is no list the operation works on.
        case IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [IrLocalRef { Local: var held }, ..] } when held == list:
          --uses;
          break;
        case IrLambda lambda when lambda.Captures.Contains(list):
        case IrBind { Local: var bound } when bound == list:
          return true;
      }

    return uses != 0 || GoProvenNull.Statements(new([statement])).Any(inner => inner switch {
      IrAssign assignment => assignment.Local == list,
      IrDeclare declaration => declaration.Local == list,
      _ => false
    });
  }

  private static IEnumerable<IrBlock> Blocks(IrStmt statement) => statement is IrBlock block ? [block] : IrTree.Blocks(statement);

}
