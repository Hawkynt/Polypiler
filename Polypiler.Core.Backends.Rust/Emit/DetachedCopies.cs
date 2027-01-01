using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Where a variable may be given a copy of a part of another and be written (#2549): <c>x0 = out.a0;</c> or
/// <c>x0 = rows[0];</c>, where the object or the list is a variable of the function that is only ever read in parts -
/// never lent, stored, returned or captured as a whole - and no path from the copy reads that part again before the
/// variable is given a new object or list, or ends. Nothing can then tell the copy from the part .NET shares: a write
/// through the copy is seen by no one but the copy. What the analysis does not follow - a loop around the copy that
/// the variable outlives, a <c>try</c> - it counts as a later read, so it may refuse a copy but never allows a wrong one.
/// </summary>
internal static class DetachedCopies {

  /// <summary>Whether a statement that gives a variable the array of a field of an object variable leaves the object's field unread after it.</summary>
  public static bool IsDetached(IrFunction function, IrStmt statement, IrFieldLoad load)
    => load.Target is IrLocalRef { Local: var holder } && Holds(function, holder)
      && Unread(function.Body, statement, holder, node => node is IrFieldLoad other && other.Field == load.Field && other.Target is IrLocalRef reference && ReferenceEquals(reference.Local, holder));

  /// <summary>Whether a statement that gives a variable the element of a list variable at a constant position leaves that element unread after it.</summary>
  public static bool IsDetached(IrFunction function, IrStmt statement, IrCollection element) {
    if (element is not { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef { Local: var holder }, IrConst { Value: var position }] } || !Holds(function, holder))
      return false;
    // A list another variable, a field or a list holds as well may be read through that one (#2852).
    if (ArrayOwnership.Statements(function.Body).Any(other => (other is IrDeclare declare && ReferenceEquals(declare.Local, holder) ? declare.Initializer
        : other is IrAssign assign && ReferenceEquals(assign.Local, holder) ? assign.Value : null) is IrLocalRef or IrFieldLoad or IrGlobalRef or IrConditional or IrCollection { Op: IrCollectionOp.ListGet }))
      return false;

    // Another constant position names another element; any other position may name this one, and so may a change of the list.
    return Unread(function.Body, statement, holder, node => node is IrCollection { Arguments: [IrLocalRef reference, ..] } other && ReferenceEquals(reference.Local, holder)
      && !(other is { Op: IrCollectionOp.ListGet, Arguments: [_, IrConst { Value: var at }] } && at != position || other.Op == IrCollectionOp.ListCount));
  }

  /// <summary>Whether a variable of an object or a list is one of the function's own, named only to read a part of it or its count.</summary>
  private static bool Holds(IrFunction function, IrLocal holder) {
    if (function.Parameters.Contains(holder) || IrTree.Nodes(function.Body).OfType<IrLambda>().Any(lambda => lambda.Captures.Contains(holder)))
      return false;

    var nodes = IrTree.Nodes(function.Body).ToList();
    var parts = nodes.SelectMany(node => node switch {
      IrFieldLoad { Target: IrLocalRef reference } => [reference],
      IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount, Arguments: [IrLocalRef reference, ..] } => [reference],
      _ => Enumerable.Empty<IrExpr>()
    }).ToHashSet(ReferenceEqualityComparer.Instance);
    return nodes.All(node => node is not IrLocalRef reference || !ReferenceEquals(reference.Local, holder) || parts.Contains(node));
  }

  /// <summary>Whether no path from a statement reads the part again before the variable is given a new value or ends.</summary>
  private static bool Unread(IrBlock body, IrStmt statement, IrLocal holder, System.Func<IrExpr, bool> reads) {
    var path = Path(body, statement);
    if (path is null)
      return false;

    bool Reads(IrStmt next) => IrTree.Nodes(next).Any(reads);
    bool Declares(IrStmt next) => ArrayOwnership.Statements(new IrBlock([next])).Any(inner => inner is IrDeclare declare && ReferenceEquals(declare.Local, holder));
    static bool IsLoop(IrStmt next) => next is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence;

    for (var level = path.Count - 1; level >= 0; --level) {
      var (block, index) = path[level];
      foreach (var next in block.Statements.Skip(index + 1)) {
        if (next is IrDeclare declared && ReferenceEquals(declared.Local, holder) || next is IrAssign assign && ReferenceEquals(assign.Local, holder))
          return !Reads(next);
        if (Reads(next))
          return false;
      }

      if (level == 0)
        break;

      // Leaving a block: a loop the variable outlives runs the statements before the copy again; a try may read it in a handler.
      var (outer, at) = path[level - 1];
      var enclosing = outer.Statements[at];
      if (IsLoop(enclosing))
        return Declares(enclosing);
      if (enclosing is IrTry)
        return false;
    }

    return true;
  }

  /// <summary>The blocks and statement positions from the body down to a statement, or <see langword="null"/>.</summary>
  private static List<(IrBlock Block, int Index)>? Path(IrBlock block, IrStmt target) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var statement = block.Statements[index];
      if (ReferenceEquals(statement, target))
        return [(block, index)];

      foreach (var inner in statement is IrBlock nested ? [nested] : IrTree.Blocks(statement)) {
        if (Path(inner, target) is { } found) {
          found.Insert(0, (block, index));
          return found;
        }
      }
    }

    return null;
  }

}
