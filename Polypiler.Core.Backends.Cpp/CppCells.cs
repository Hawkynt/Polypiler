using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The captured variables of a function that live in a cell it shares with its closures. A closure captures variables,
/// not values, but nobody can tell the two apart where nothing writes the variable once it has its value (#4983): a
/// closure holds a copy of such a number or reference, <c>[n]</c>.
/// </summary>
internal static class CppCells {

  /// <summary>Finds the variables.</summary>
  /// <param name="function">The function.</param>
  /// <param name="captured">The variables its closures capture.</param>
  /// <param name="isShared">Whether a container in a variable is held by a pointer, which every copy of it shares.</param>
  public static HashSet<IrLocal> Of(IrFunction function, IReadOnlySet<IrLocal> captured, Func<IrLocal, bool> isShared) {
    if (captured.Count == 0)
      return [];

    // Variables of two blocks are equal where their names and types are: all of them are written one way.
    HashSet<IrLocal> written = [
      .. CppOperandOrder.Assigned(function.Body),
      .. IrReferences.Bound(function),
      .. IrClosures.Within(function.Body).OfType<IrDeclare>().Where(declare => declare.Initializer is null).Select(declare => declare.Local)
    ];
    HashSet<IrLocal> given = [.. function.Parameters, .. IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Parameters)];
    return [.. captured.Where(local => written.Contains(local) || !IsCheap(local))];

    // A function value in a local has a cell already where it is made; copying it would allocate once for each closure.
    bool IsCheap(IrLocal local) => local.Type is { IsNumeric: true } || local.Type.Representation == IrType.Bool
      || (local.Type.IsObject && !CppExceptions.IsException(local.Type))
      || (local.Type.IsFunction && given.Contains(local))
      || (CppForm.IsContainer(local.Type) && isShared(local));
  }

}
