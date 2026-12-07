using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// Where a module uses a volatile pointer or view (#146). A backend that has no form of a volatile access
/// refuses each of these by name instead of writing plain accesses its own compiler or runtime may merge,
/// hoist or drop.
/// </summary>
public static class IrVolatileTypes {

  /// <summary>Each volatile type a function of the module uses, once per function: in a parameter, a local or a node.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The function and the type, in the order of the functions and of their first use.</returns>
  public static IReadOnlyList<(string Function, IrType Type)> Of(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return [.. module.Functions.SelectMany(function => function.Parameters.Concat(function.Locals).Select(local => local.Type)
      .Concat(IrTree.Nodes(function.Body).Select(node => node.Type))
      .Where(type => type.IsVolatile).Distinct().Select(type => (function.Name, type)))];
  }

}
