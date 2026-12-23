using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>The statements of a body and the variables it writes, as the effect summaries (<see cref="IrEffects"/>) and the passes of the optimizer count them.</summary>
public static class IrBodies {

  /// <summary>Every statement of a block, the statements of the blocks within included, in pre-order.</summary>
  public static IEnumerable<IrStmt> Statements(IrBlock block) => block.Statements.SelectMany(All);

  private static IEnumerable<IrStmt> All(IrStmt statement) {
    yield return statement;
    var inner = statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements);
    foreach (var nested in inner.SelectMany(All))
      yield return nested;
  }

  /// <summary>How often a block writes each variable other than by its declaration of it: assignments, steps, bindings, the resource of a using, the element of a loop over a sequence, a store into a field of it and a reference bound to it.</summary>
  /// <param name="body">The block, its lambdas included.</param>
  /// <returns>The number of writes of each variable written.</returns>
  public static Dictionary<IrLocal, int> Writes(IrBlock body) {
    var writes = new Dictionary<IrLocal, int>();
    foreach (var statement in Statements(body))
      if (statement is IrAssign assign)
        writes[assign.Local] = writes.GetValueOrDefault(assign.Local) + 1;
      else if (statement is IrUsing scope)
        writes[scope.Resource] = writes.GetValueOrDefault(scope.Resource) + 1;
      else if (statement is IrForEachSequence loop)
        writes[loop.Element] = writes.GetValueOrDefault(loop.Element) + 1;
      else if (statement is IrFieldStore { Target: var target } && Root(target) is { } root)
        writes[root] = writes.GetValueOrDefault(root) + 1;

    foreach (var node in body.Statements.SelectMany(IrTree.Nodes))
      if (node is IrStep { Target: IrLocalRef { Local: var stepped } })
        writes[stepped] = writes.GetValueOrDefault(stepped) + 1;
      else if (node is IrBind bind)
        writes[bind.Local] = writes.GetValueOrDefault(bind.Local) + 1;
      // A variable bound to a reference may be written through it, by the call it is passed to or later (ADR 0013).
      else if (node is IrRef { Place: var place } && IrReferences.Root(place) is { IsReference: false } passed)
        writes[passed] = writes.GetValueOrDefault(passed) + 1;

    return writes;
  }

  /// <summary>The variable a place of a field store is a part of; <see langword="null"/> for an array element.</summary>
  private static IrLocal? Root(IrExpr place) => place switch {
    IrLocalRef reference => reference.Local,
    IrFieldLoad load => Root(load.Target),
    _ => null
  };

}
