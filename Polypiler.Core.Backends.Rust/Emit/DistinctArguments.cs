using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Whether every call of a function gives some of its array parameters arrays that are two whatever happens: then
/// whether two variables hold one array is whether they hold the same parameter (#3163).
/// </summary>
/// <remarks>
/// Known apart are two variables given nothing but new arrays, such a variable and a parameter its function never
/// assigns, a new array and anything, and two such parameters where the calls of that function keep them apart in turn.
/// Everything else - an element, a field, a variable given another's array, one a closure shares - may be one array.
/// </remarks>
internal static class DistinctArguments {

  /// <summary>Whether no call of a function in the module may pass one array as two of the parameters.</summary>
  /// <param name="module">The module.</param>
  /// <param name="function">The function; a caller outside the module borrows what it writes, so it passes two arrays there.</param>
  /// <param name="parameters">The positions of the parameters.</param>
  /// <returns><see langword="false"/> where one call may, or where the calls are not known: a method, and a function used as a value.</returns>
  public static bool Of(IrModule module, IrFunction function, IReadOnlyList<int> parameters) => Of(module, function, parameters, []);

  private static bool Of(IrModule module, IrFunction function, IReadOnlyList<int> parameters, HashSet<string> seen) {
    // Met again on the way: the calls of its own keep the arrays apart where the first call does.
    if (!seen.Add(function.Name + ":" + string.Join(",", parameters)))
      return true;

    if (IsMethod(module, function.Name))
      return false;

    foreach (var caller in module.Functions) {
      var nodes = IrTree.Nodes(caller.Body).ToList();
      if (nodes.Any(node => node is IrFunctionRef reference && reference.Function == function.Name))
        return false;

      foreach (var call in nodes.OfType<IrCall>().Where(call => call.Function == function.Name))
        for (var later = 1; later < parameters.Count; ++later)
          for (var earlier = 0; earlier < later; ++earlier)
            if (!Apart(module, caller, nodes, call.Arguments[parameters[earlier]], call.Arguments[parameters[later]], seen))
              return false;
    }

    return !module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)
      .Any(node => node is IrCall call && call.Function == function.Name || node is IrFunctionRef reference && reference.Function == function.Name);
  }

  /// <summary>Whether a function is the body of a method or a constructor, which no call by name reaches.</summary>
  private static bool IsMethod(IrModule module, string function)
    => module.Types.OfType<IrClassType>().SelectMany(type => type.Functions).Concat(module.Types.OfType<IrInterfaceType>().SelectMany(type => type.Functions)).Contains(function);

  private static bool Apart(IrModule module, IrFunction caller, List<IrExpr> nodes, IrExpr first, IrExpr second, HashSet<string> seen) {
    if (IsNew(first) || IsNew(second))
      return true;

    if (first is not IrLocalRef { Local: var one } || second is not IrLocalRef { Local: var other } || one == other)
      return false;

    bool firstMade = Made(caller, nodes, one), secondMade = Made(caller, nodes, other);
    int firstAt = Parameter(caller, nodes, one), secondAt = Parameter(caller, nodes, other);
    return firstMade && secondMade || firstMade && secondAt >= 0 || firstAt >= 0 && secondMade
      || firstAt >= 0 && secondAt >= 0 && Of(module, caller, [firstAt, secondAt], seen);
  }

  private static bool IsNew(IrExpr value) => value is IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf };

  /// <summary>Whether a variable is given new arrays only, each by a statement of its function.</summary>
  private static bool Made(IrFunction caller, List<IrExpr> nodes, IrLocal local) {
    if (caller.Parameters.Contains(local) || IsShared(nodes, local))
      return false;

    var values = ArrayOwnership.Statements(caller.Body).Select(statement => statement switch {
      IrDeclare declare when declare.Local == local => declare.Initializer,
      IrAssign assign when assign.Local == local => assign.Value,
      _ => null
    }).OfType<IrExpr>().ToList();
    return values.Count > 0 && values.All(IsNew);
  }

  /// <summary>The position of a parameter its function never assigns, or -1.</summary>
  private static int Parameter(IrFunction caller, List<IrExpr> nodes, IrLocal local)
    => IsShared(nodes, local) || ArrayOwnership.Statements(caller.Body).Any(statement => statement is IrAssign assign && assign.Local == local)
      ? -1
      : caller.Parameters.ToList().IndexOf(local);

  /// <summary>Whether something but a statement of its function may assign a variable: a reference, a closure, an assignment inside an expression.</summary>
  private static bool IsShared(List<IrExpr> nodes, IrLocal local) => local.IsReference || nodes.Any(node => node switch {
    IrRef { Place: IrLocalRef reference } => reference.Local == local,
    IrLambda lambda => lambda.Captures.Contains(local),
    IrBind bind => bind.Local == local,
    IrBlockValue block => ArrayOwnership.Statements(block.Body).Any(statement => statement is IrAssign assign && assign.Local == local),
    _ => false
  });

}
