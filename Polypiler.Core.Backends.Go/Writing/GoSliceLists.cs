using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The lists one variable names from its declaration on (#3853): the variable is the slice itself, and its
/// address, which never changes, is the list to every other holder.
/// </summary>
internal static class GoSliceLists {

  /// <summary>
  /// The variables of a function that are declared once, with a list made there, that nothing gives another
  /// list, and that an operation on lists works on; one that is only passed on stays the pointer it is read as.
  /// </summary>
  /// <param name="function">The function.</param>
  public static IReadOnlySet<IrLocal> Variables(IrFunction function) {
    var (declared, others) = (new HashSet<IrLocal>(), new HashSet<IrLocal>(function.Parameters));
    var nodes = IrTree.Nodes(function.Body).ToList();
    foreach (var statement in Statements(function, nodes))
      switch (statement) {
        case IrDeclare { Local.Type.IsList: true } declaration:
          if (!GoNullness.IsMadeList(declaration.Initializer) || !declared.Add(declaration.Local))
            others.Add(declaration.Local);

          break;
        case IrAssign assignment:
          others.Add(assignment.Local);
          break;
        case IrForEachCollection loop:
          others.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrForEachSequence loop:
          others.Add(loop.Element);
          break;
      }

    if (declared.Count == 0)
      return declared;

    others.UnionWith(nodes.OfType<IrBind>().Select(bind => bind.Local));
    others.UnionWith(nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Parameters));
    // What a call writes through a reference.
    others.UnionWith(IrReferences.Bound(function));
    declared.ExceptWith(others);
    declared.IntersectWith(nodes.Select(Operated).Concat(Statements(function, nodes).OfType<IrForEachCollection>().Select(loop => Named(loop.Collection))).OfType<IrLocal>());
    return declared;
  }

  /// <summary>
  /// The arrays a function returns that are the slice of such a variable: nothing but operations, all of the
  /// function's own body, ever named the list, and no handler can read it behind the <c>return</c>, so its elements need no copy.
  /// </summary>
  /// <param name="function">The function.</param>
  /// <param name="variables">What <see cref="Variables"/> gives of it.</param>
  public static IReadOnlySet<IrExpr> Returned(IrFunction function, IReadOnlySet<IrLocal> variables) {
    var returned = new HashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    if (variables.Count == 0)
      return returned;

    var nodes = IrTree.Nodes(function.Body).ToList();
    var statements = Statements(function, nodes).ToList();
    if (statements.Any(statement => statement is IrTry or IrUsing))
      return returned;

    foreach (var statement in statements)
      if (statement is IrReturn { Value: IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [IrLocalRef { Local: var list }] } copy } && variables.Contains(list)
        && !nodes.OfType<IrLambda>().Any(lambda => lambda.Captures.Contains(list))
        && nodes.Count(node => node is IrLocalRef { Local: var read } && read == list)
          == nodes.Count(node => Operated(node) == list) + statements.Count(inner => inner is IrForEachCollection loop && Named(loop.Collection) == list))
        returned.Add(copy);

    return returned;
  }

  /// <summary>The variable an operation on lists works on; a list made of elements works on none.</summary>
  private static IrLocal? Operated(IrExpr node)
    => node is IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [var list, ..] } && list.Type.IsList ? Named(list) : null;

  private static IrLocal? Named(IrExpr list) => list is IrLocalRef { Local: { Type.IsList: true } local } ? local : null;

  /// <summary>The statements of a function, those of its closures as well.</summary>
  private static IEnumerable<IrStmt> Statements(IrFunction function, IEnumerable<IrExpr> nodes)
    => nodes.OfType<IrLambda>().SelectMany(lambda => GoProvenNull.Statements(lambda.Body)).Concat(GoProvenNull.Statements(function.Body));

}
