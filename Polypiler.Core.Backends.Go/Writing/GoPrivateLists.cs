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

  /// <summary>The operations of a block, and of the closures in it, that change a list, a map or a set nothing but its variable can reach yet, by reference.</summary>
  /// <param name="block">The body of a function.</param>
  /// <param name="found">Receives them.</param>
  public static void Changes(IrBlock block, HashSet<IrExpr> found) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var statement = block.Statements[index];
      if (statement is IrDeclare { Local: var own, Initializer: IrCollection { Op: var made } } && IrCollections.Constructs(made))
        found.UnionWith(block.Statements.Skip(index + 1).TakeWhile(next => !Exposes(next, own)).SelectMany(IrTree.Nodes)
          .Where(node => node is IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [IrLocalRef { Local: var changed }, ..] } && changed == own));

      foreach (var inner in Blocks(statement).Concat(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>().Select(lambda => lambda.Body)))
        Changes(inner, found);
    }
  }

  /// <summary>
  /// The changes of collections made in the run of a body that a loop does not go over (#4465). A variable that only
  /// ever gets collections made on the spot, and that no closure captures and no call gets by reference, holds
  /// none a parameter came with and none another such variable holds.
  /// </summary>
  /// <param name="function">The function.</param>
  /// <param name="called">Receives those of every such variable: behind a call from a loop, the collection was made after the loop began.</param>
  /// <param name="beside">Receives those in the body of a loop over a parameter nothing writes or over another such variable, and those of a variable the body declares, by the loop.</param>
  public static void Made(IrFunction function, HashSet<IrExpr> called, Dictionary<IrStmt, HashSet<IrExpr>> beside) {
    // A variable is its name and its type: one that is something else in another block is none of them there either.
    var closures = IrTree.Nodes(function.Body).OfType<IrLambda>().ToList();
    List<IrLocal> parameters = [.. function.Parameters, .. closures.SelectMany(closure => closure.Parameters)];
    List<IrBlock> bodies = [function.Body, .. closures.Select(closure => closure.Body)];
    var (made, others) = (new HashSet<IrLocal>(), new HashSet<IrLocal>(parameters.Where(parameter => parameter.IsReference).Concat(closures.SelectMany(closure => closure.Captures))));
    foreach (var body in bodies)
      Values(body, made, others);

    var given = parameters.Except(others.Concat(made)).ToHashSet();
    made.ExceptWith(others.Concat(parameters));
    foreach (var body in bodies) {
      called.UnionWith(Operations(body, made));
      foreach (var loop in GoProvenNull.Statements(body).OfType<IrForEachCollection>()) {
        var walked = (loop.Collection as IrLocalRef)?.Local;
        var isApart = walked is not null && (given.Contains(walked) || made.Contains(walked));
        var changed = isApart ? made.Where(local => local != walked) : GoProvenNull.Statements(loop.Body).OfType<IrDeclare>().Select(declaration => declaration.Local).Where(made.Contains);
        beside[loop] = new(Operations(loop.Body, changed.ToHashSet()), ReferenceEqualityComparer.Instance);
      }
    }
  }

  /// <summary>Adds the variables a body makes a collection for, and to <paramref name="others"/> those that get or may get anything else.</summary>
  private static void Values(IrBlock body, HashSet<IrLocal> made, HashSet<IrLocal> others) {
    foreach (var statement in GoProvenNull.Statements(body))
      switch (statement) {
        case IrDeclare { Local: var declared, Initializer: var initializer }:
          (IsMade(initializer) ? made : others).Add(declared);
          break;
        case IrAssign { Local: var assigned, Value: var value }:
          (IsMade(value) ? made : others).Add(assigned);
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

  private static bool IsMade(IrExpr? value) => value is IrCollection { Op: var made } && IrCollections.Constructs(made);

  /// <summary>The operations of a block on the collections of variables.</summary>
  private static IEnumerable<IrExpr> Operations(IrBlock block, HashSet<IrLocal> locals)
    => IrTree.Nodes(block).Where(node => node is IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [IrLocalRef { Local: var held }, ..] } && locals.Contains(held));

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
