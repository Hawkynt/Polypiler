using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The methods of a module a call may choose between, which therefore share a name and a signature in Go: a
/// method and what overrides it, and a method of an interface and everything that implements it (#3628). Two
/// methods of interfaces are one slot where a method of a class implements both.
/// </summary>
internal static class GoSlots {

  /// <summary>The slots of a module.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The function that stands for the slot of a method, by the function of the method.</returns>
  public static Dictionary<string, string> Of(IrModule module) {
    var joined = new Dictionary<string, string>(StringComparer.Ordinal);
    string Find(string function) {
      while (joined.TryGetValue(function, out var next) && next != function)
        function = next;

      return function;
    }

    var methods = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).ToList();
    foreach (var method in methods)
      foreach (var implemented in method.Implements)
        joined[Find(implemented.Function)] = Find(method.Root.Function);

    return methods.Select(method => (method.Function, Root: method.Root.Function))
      .Concat(module.Types.OfType<IrInterfaceType>().SelectMany(type => type.Methods).Select(method => (method.Function, Root: method.Function)))
      .ToDictionary(method => method.Function, method => Find(method.Root), StringComparer.Ordinal);
  }

}
