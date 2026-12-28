using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The rows a function takes out of an array of arrays for good (#4055): <c>x = r[0]</c>, where a variable of the block
/// holds the container and nothing reads that row afterwards. Whether another name of the container still reaches the row is
/// for <see cref="CppForms"/> to say.
/// </summary>
internal static class CppTakenRows {

  /// <summary>Finds the rows of a function.</summary>
  /// <param name="body">The body of the function.</param>
  /// <param name="captured">The variables its closures capture.</param>
  /// <returns>The loads that take a row, with the variable that holds the container.</returns>
  public static IEnumerable<(IrExpr Load, IrLocal Container)> Of(IrBlock body, IReadOnlySet<IrLocal> captured) {
    foreach (var block in IrTree.Nodes(body).OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(body).SelectMany(Blocks))
      for (var index = 0; index < block.Statements.Count; ++index)
        if (block.Statements[index] is IrDeclare { Local: var local, Initializer: not null } && IsNested(local.Type) && !captured.Contains(local))
          foreach (var load in Taken(local, new([.. block.Statements.Skip(index + 1)])))
            yield return (load, local);
  }

  private static bool IsNested(IrType type) => type is { IsArray: true } or { IsList: true } && CppForm.IsContainer(type.Element!);

  /// <summary>A block and the blocks in it, those of a lambda aside.</summary>
  /// <param name="block">The block.</param>
  public static IEnumerable<IrBlock> Blocks(IrBlock block) => block.Statements.SelectMany(IrTree.Blocks).SelectMany(Blocks).Prepend(block);

  /// <summary>The loads that take a row out of a container, by what follows its declaration.</summary>
  private static IEnumerable<IrExpr> Taken(IrLocal container, IrBlock rest) {
    var nodes = IrTree.Nodes(rest).ToList();
    var reads = nodes.Where(node => RowOf(node, container) is not null).ToList();
    // Every use is the container of such a load, and the variable holds one container all the time.
    if (reads.Count != nodes.Count(node => node is IrLocalRef { Local: var used } && used == container)
      || nodes.Any(node => node is IrBind { Local: var bound } && bound == container)
      || IrBodies.Statements(rest).Any(statement => Given(statement) == container))
      return [];

    // What a loop inside reads stands before or behind the statement as a whole; a node that stands in two places is no last read.
    var last = reads.GroupBy(read => RowOf(read, container)).Select(row => row.Last()).ToHashSet(ReferenceEqualityComparer.Instance);
    return Once(rest).Select(Value).OfType<IrExpr>().Where(value => last.Contains(value) && reads.Count(read => ReferenceEquals(read, value)) == 1);
  }

  /// <summary>The number of the row an expression loads from a container, <see langword="null"/> for any other expression.</summary>
  private static long? RowOf(IrExpr expression, IrLocal container) => expression switch {
    IrArrayLoad { Array: IrLocalRef { Local: var array }, Index: IrConst { Value: var row } } when array == container => row,
    IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef { Local: var list }, IrConst { Value: var row }] } when list == container => row,
    _ => null
  };

  /// <summary>The statements that run at most once each time a block does.</summary>
  private static IEnumerable<IrStmt> Once(IrBlock block) => block.Statements.SelectMany(statement => statement is IrIf or IrBlock ? IrTree.Blocks(statement).SelectMany(Once) : [statement]);

  /// <summary>The variable a statement gives a value.</summary>
  private static IrLocal? Given(IrStmt statement) => statement switch {
    IrDeclare { Local: var local } => local,
    IrAssign { Local: var local } => local,
    _ => null
  };

  /// <summary>The value a statement gives a variable, or the caller.</summary>
  private static IrExpr? Value(IrStmt statement) => statement switch {
    IrDeclare { Initializer: { } value } => value,
    IrAssign { Value: var value } => value,
    IrReturn { Value: { } value } => value,
    _ => null
  };

}
