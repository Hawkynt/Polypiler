using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The appends to lists nothing but one variable can reach yet (#3107): the list was made by the
/// declaration of the variable, and until the append the variable stood for nothing but operations on the
/// list and calls that do not keep it (#4500). No call can read such a list, and after a panic nobody does, so when it gets its elements cannot be seen.
/// The changes of such a list, map or set alike, are none of a collection a loop goes over (#4457).
/// </summary>
internal static class GoPrivateLists {

  /// <summary>The appends of a function to private lists, and the calls that hand one on with the position of the parameter that gets it, by reference.</summary>
  /// <param name="function">The function.</param>
  /// <param name="given">The parameters that are private lists when the function starts.</param>
  /// <param name="isLent">Whether a call leaves the list it gives a parameter to the caller alone.</param>
  public static (HashSet<IrStmt> Appends, IReadOnlyList<(IrExpr Call, int Index)> Handed) Appends(IrFunction function, IEnumerable<IrLocal> given, Func<IrExpr, int, bool> isLent) {
    var found = new Found(new(ReferenceEqualityComparer.Instance), [], isLent);
    foreach (var parameter in given)
      found.Collect(function.Body.Statements, parameter);

    found.Visit(function.Body);
    return (found.Appends, found.Handed);
  }

  /// <summary>
  /// The operations of a function, and of the closures in it, that change a list, a map or a set nothing but its variable
  /// can reach yet, by reference. The declaration of the variable made it, or an assignment (#4479) to one no closure
  /// captures and that is no parameter by reference: a call might give such a variable another collection in between.
  /// </summary>
  /// <param name="function">The function.</param>
  /// <param name="makers">The functions every call of which returns a collection of its own.</param>
  /// <param name="found">Receives them.</param>
  public static void Changes(IrFunction function, IReadOnlySet<string> makers, HashSet<IrExpr> found) {
    var closures = IrTree.Nodes(function.Body).OfType<IrLambda>().ToList();
    HashSet<IrLocal> shared = [
      .. function.Parameters.Concat(closures.SelectMany(closure => closure.Parameters)).Where(parameter => parameter.IsReference),
      .. closures.SelectMany(closure => closure.Captures)
    ];
    Changes(function.Body, shared, makers, found);
  }

  private static void Changes(IrBlock block, HashSet<IrLocal> shared, IReadOnlySet<string> makers, HashSet<IrExpr> found) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var statement = block.Statements[index];
      if (Makes(statement, shared, makers) is { } own)
        Follow(block.Statements.Skip(index + 1), own, shared, found);

      foreach (var inner in Blocks(statement).Concat(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>().Select(lambda => lambda.Body)))
        Changes(inner, shared, makers, found);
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
  private static void Moves(IrBlock block, IReadOnlySet<string> makers, HashSet<IrStmt> found) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      if (block.Statements[index] is IrDeclare { Local: var own, Initializer: var value } && IsMade(value, makers)) {
        var rest = block.Statements.Skip(index + 1).SkipWhile(next => !Exposes(next, own)).ToList();
        if (rest.Count > 0 && Handed(rest[0]) is var (from, _) && from == own && !rest.Skip(1).SelectMany(IrTree.Nodes).Any(node => node is IrLocalRef { Local: var used } && used == own))
          found.Add(rest[0]);
      }

      foreach (var inner in Blocks(block.Statements[index]))
        Moves(inner, makers, found);
    }
  }

  /// <summary>The variable a statement gives a collection made on the spot; <see langword="null"/> where it gives none.</summary>
  private static IrLocal? Makes(IrStmt statement, HashSet<IrLocal> shared, IReadOnlySet<string> makers) => statement switch {
    IrDeclare { Local: var declared, Initializer: var value } when IsMade(value, makers) => declared,
    IrAssign { Local: var assigned, Value: var value } when IsMade(value, makers) && !shared.Contains(assigned) => assigned,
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
  /// <param name="makers">The functions every call of which returns a collection of its own.</param>
  public static Variables Of(IrFunction function, IReadOnlySet<string> makers) {
    // A variable is its name and its type: one that is something else in another block is none of them there either.
    var closures = IrTree.Nodes(function.Body).OfType<IrLambda>().ToList();
    List<IrLocal> parameters = [.. function.Parameters, .. closures.SelectMany(closure => closure.Parameters)];
    var captured = closures.SelectMany(closure => closure.Captures).ToHashSet();
    var (made, others) = (new HashSet<IrLocal>(), parameters.Where(parameter => parameter.IsReference).ToHashSet());
    foreach (var body in closures.Select(closure => closure.Body).Prepend(function.Body))
      Values(body, makers, made, others);

    var all = made.Except(others.Concat(parameters)).ToHashSet();
    return new(parameters.Except(others.Concat(made).Concat(captured)).ToHashSet(), all.Except(captured).ToHashSet(), all);
  }

  /// <summary>Adds the variables a body makes a collection for, and to <paramref name="others"/> those that get or may get anything else.</summary>
  private static void Values(IrBlock body, IReadOnlySet<string> makers, HashSet<IrLocal> made, HashSet<IrLocal> others) {
    var moves = new HashSet<IrStmt>(ReferenceEqualityComparer.Instance);
    Moves(body, makers, moves);
    foreach (var statement in GoProvenNull.Statements(body))
      switch (statement) {
        case IrDeclare { Local: var declared, Initializer: var initializer }:
          (IsMade(initializer, makers) || moves.Contains(statement) ? made : others).Add(declared);
          break;
        case IrAssign { Local: var assigned, Value: var value }:
          (IsMade(value, makers) || moves.Contains(statement) ? made : others).Add(assigned);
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

  /// <summary>Whether a value is a collection made on the spot, nothing else can reach.</summary>
  /// <param name="value">The value.</param>
  /// <param name="makers">The functions every call of which returns a collection of its own.</param>
  public static bool IsMade(IrExpr? value, IReadOnlySet<string> makers)
    => (value is IrCollection { Op: var made } && IrCollections.Constructs(made)) || (value is not null && GoApartLists.Direct(value) is var (function, _) && makers.Contains(function));

  /// <summary>
  /// The functions every call of which returns a collection of its own (#4521): each value they return is made on the
  /// spot, or held by a variable that only ever gets such ones and is used for nothing else but operations on it.
  /// </summary>
  /// <param name="module">The module.</param>
  public static IReadOnlySet<string> Makers(IrModule module) {
    var open = module.Functions.Where(function => function.ReturnType.IsCollection && !IrSequences.Suspends(function.Body)).ToList();
    var found = new HashSet<string>(StringComparer.Ordinal);
    while (open.RemoveAll(function => ReturnsOwn(function, found) && found.Add(function.Name)) > 0) {
    }

    return found;
  }

  private static bool ReturnsOwn(IrFunction function, HashSet<string> makers) {
    var returned = GoProvenNull.Statements(function.Body).OfType<IrReturn>().Select(statement => statement.Value).Where(value => !IsMade(value, makers)).ToList();
    var held = returned.OfType<IrLocalRef>().Select(value => value.Local).ToHashSet();
    // Every use but an operation on the collection is one of the returns.
    return returned.All(value => value is IrLocalRef) && (held.Count == 0 || held.IsSubsetOf(Of(function, makers).Made))
      && held.All(local => Uses(function.Body, local) == returned.Count(value => ((IrLocalRef)value!).Local == local));
  }

  /// <summary>How often a body uses a variable for anything but an operation on the collection it holds.</summary>
  private static int Uses(IrBlock body, IrLocal local)
    => IrTree.Nodes(body).Count(node => node is IrLocalRef { Local: var used } && used == local) - Operations(body, held => held == local).Count();

  /// <summary>The operations of a block on the collections of variables.</summary>
  /// <param name="block">The block.</param>
  /// <param name="isOne">Whether a variable is one of them.</param>
  public static IEnumerable<IrExpr> Operations(IrBlock block, Func<IrLocal, bool> isOne)
    => IrTree.Nodes(block).Where(node => node is IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [IrLocalRef { Local: var held }, ..] } && isOne(held));

  /// <summary>What a function does to its private lists.</summary>
  /// <param name="Appends">The appends.</param>
  /// <param name="Handed">The calls that hand one on, with the position of the parameter.</param>
  /// <param name="IsLent">Whether a call leaves the list it gives a parameter to the caller alone.</param>
  private sealed record Found(HashSet<IrStmt> Appends, List<(IrExpr Call, int Index)> Handed, Func<IrExpr, int, bool> IsLent) {

    /// <summary>Adds what a block does to the lists its declarations make.</summary>
    public void Visit(IrBlock block) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        if (statement is IrDeclare { Local: var list, Initializer: { } made } && GoNullness.IsMadeList(made))
          this.Collect(block.Statements.Skip(index + 1), list);

        foreach (var inner in Blocks(statement))
          this.Visit(inner);
      }
    }

    /// <summary>Adds what statements do to a list up to the first one that uses it for anything else.</summary>
    public void Collect(IEnumerable<IrStmt> statements, IrLocal list) {
      foreach (var next in statements.TakeWhile(next => !Exposes(next, list, this.IsLent)))
        this.Collect(next, list);
    }

    /// <summary>Adds what a statement does to a list; a <c>try</c> is left out, since its handlers may read the list after a panic.</summary>
    private void Collect(IrStmt statement, IrLocal list) {
      if (statement is IrTry)
        return;

      if (Appended(statement) is { List: IrLocalRef { Local: var appended } } && appended == list)
        this.Appends.Add(statement);

      // A block or a closure within an expression may have a handler of its own.
      var nodes = IrTree.Expressions(statement).SelectMany(IrTree.Nodes).ToList();
      if (!nodes.Any(node => node is IrBlockValue or IrLambda))
        this.Handed.AddRange(nodes.SelectMany(node => Given(node, list).Select(index => (node, index))));

      foreach (var inner in Blocks(statement).SelectMany(block => block.Statements))
        this.Collect(inner, list);
    }

  }

  /// <summary>The positions of the parameters a call by name gives a variable.</summary>
  private static IEnumerable<int> Given(IrExpr node, IrLocal local) => GoApartLists.Direct(node) is var (_, arguments)
    ? Enumerable.Range(0, arguments.Count).Where(index => arguments[index] is IrLocalRef { Local: var given } && given == local)
    : [];

  /// <summary>The list and the value of an append; <see langword="null"/> for any other statement.</summary>
  public static (IrExpr List, IrExpr Value)? Appended(IrStmt statement)
    => statement is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var list, var value] } } ? (list, value) : null;

  /// <summary>Whether a statement uses a variable for anything but operations on the collection it holds, or gives it another value.</summary>
  /// <param name="statement">The statement.</param>
  /// <param name="list">The variable.</param>
  /// <param name="isLent">Whether a call leaves the list it gives a parameter to the caller alone; without it none does.</param>
  public static bool Exposes(IrStmt statement, IrLocal list, Func<IrExpr, int, bool>? isLent = null) {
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
        // Given twice, the list would have two names in the function.
        case IrCall or IrMethodCall when isLent is not null && Given(node, list).ToList() is [var index] && isLent(node, index):
          --uses;
          break;
      }

    return uses != 0 || GoProvenNull.Statements(new([statement])).Any(inner => inner switch {
      IrAssign assignment => assignment.Local == list,
      IrDeclare declaration => declaration.Local == list,
      _ => false
    });
  }

  private static IEnumerable<IrBlock> Blocks(IrStmt statement) => statement is IrBlock block ? [block] : IrTree.Blocks(statement);

}
