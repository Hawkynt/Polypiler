using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary>
  /// The marks of the frozen boundary (#3753): each names a field of a type of the module, a global or a static field of it, or a function
  /// of it, and each holds or gives an Array or a list - the only values <c>Object.freeze</c> may have frozen.
  /// </summary>
  private static void FrozenBoundary(IrModule module, IReadOnlyDictionary<string, IrFunction> functions, List<Diagnostic> diagnostics) {
    var boundary = module.FrozenBoundary;
    static bool Holds(IrType type) => IrFrozenBoundary.Holds(type);
    var fields = module.Types.Where(type => type.IsDefined).SelectMany(type => type.Fields).ToHashSet(ReferenceEqualityComparer.Instance);
    foreach (var field in boundary.Fields)
      if (!fields.Contains(field))
        diagnostics.Add(Error(field.Name, "the frozen boundary marks a field of no type of the module"));
      else if (!Holds(field.Type))
        diagnostics.Add(Error(field.Name, $"the frozen boundary marks a field of the type {field.Type}, which holds no Array"));

    var globals = module.Globals.Concat(module.Types.OfType<IrClassType>().Where(type => type.IsDefined).SelectMany(type => type.StaticFields)).ToHashSet(ReferenceEqualityComparer.Instance);
    foreach (var global in boundary.Globals)
      if (!globals.Contains(global))
        diagnostics.Add(Error(global.Name, "the frozen boundary marks a global that is not the module's"));
      else if (!Holds(global.Type))
        diagnostics.Add(Error(global.Name, $"the frozen boundary marks a global of the type {global.Type}, which holds no Array"));

    foreach (var constant in boundary.Constants)
      if (!module.Constants.Contains(constant, ReferenceEqualityComparer.Instance))
        diagnostics.Add(Error(constant.Name, "the frozen boundary marks a constant that is not the module's"));
      else if (!constant.Type.IsArray)
        diagnostics.Add(Error(constant.Name, $"the frozen boundary marks a constant of the type {constant.Type}, which holds no Array"));

    foreach (var result in boundary.Results)
      if (!functions.TryGetValue(result, out var function))
        diagnostics.Add(Error(result, "the frozen boundary marks the result of a function the module does not declare"));
      else if (!Holds(function.ReturnType))
        diagnostics.Add(Error(result, $"the frozen boundary marks a result of the type {function.ReturnType}, which is no Array"));
  }

}
