using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary>
  /// Checks what a module shows a caller in another language (#2601): the defaults of a function
  /// (<see cref="IrFunction.Defaults"/>) are no more than its parameters after the receiver, each a
  /// constant of its parameter's type; an overload (<see cref="IrFunction.OverloadOf"/>) names another
  /// function of the module, which is no overload itself and takes other parameters; a declaration stands
  /// in a class or an interface of the module (<see cref="IrTypeDeclaration.Nesting"/>), under a name,
  /// and in no cycle; and a global that is read-only or a constant (<see cref="IrGlobal.Mutability"/>)
  /// has an initializer, a constant number, truth value or string for a constant, and nothing writes it.
  /// </summary>
  private static void Surface(IrModule module, Dictionary<string, IrFunction> functions, Dictionary<string, Member> members, List<Diagnostic> diagnostics) {
    foreach (var function in module.Functions) {
      var after = members.TryGetValue(function.Name, out var member) && !member.IsStatic ? function.Parameters.Count - 1 : function.Parameters.Count;
      var defaulted = function.Parameters.TakeLast(function.Defaults.Count).ToList();
      if (function.Defaults.Count > after || function.Defaults.Where((value, index) => !IsDefault(value, defaulted[index].Type)).Any())
        diagnostics.Add(Error(function.Name, $"{function.Defaults.Count} defaults, which are not constants of that many of its last parameters"));

      if (function.OverloadOf is { } other && (other == function.Name || functions.GetValueOrDefault(other) is not { OverloadOf: null } overloaded
          || overloaded.Parameters.Select(parameter => parameter.Type).SequenceEqual(function.Parameters.Select(parameter => parameter.Type))))
        diagnostics.Add(Error(function.Name, $"an overload of '{other}', which is no other function of the module of its own name with other parameters"));
    }

    var declared = module.Types.ToHashSet();
    foreach (var type in module.Types.Where(type => type.Nesting is not null)) {
      var outer = type.Nesting!.Outer;
      if (type.Nesting.Name.Length == 0 || outer is not null && (!declared.Contains(outer) || outer is not (IrClassType or IrInterfaceType) || CyclesBack(type)))
        diagnostics.Add(Error(type.Name, "a nested declaration without a name, or in no class or interface of the module, or in itself"));
    }

    var written = module.Functions.SelectMany(function => function.Body.Statements.SelectMany(Statements)).OfType<IrGlobalAssign>().Select(assignment => assignment.Global).ToHashSet();
    foreach (var global in module.Globals.Where(global => global.Mutability != IrGlobalMutability.Mutable))
      if (global.Initializer is null || written.Contains(global)
          || global.Mutability == IrGlobalMutability.Constant && global.Initializer is not (IrConst { Type.IsNumeric: true } or IrConst { Type.Kind: IrTypeKind.Bool } or IrStrConst))
        diagnostics.Add(Error(global.Name, $"a {global.Mutability.ToString().ToLowerInvariant()} global without an initializer of its kind, or one that a function writes"));
  }

  /// <summary>Whether a value can be a default of a parameter: a constant of its type, or none of an optional or null of it.</summary>
  private static bool IsDefault(IrExpr value, IrType type)
    => (value is IrConst or IrStrConst or IrNull || value is IrNone && type.IsOptional) && value.Type == type;

  /// <summary>Whether the chain of outer declarations of a declaration comes back to it.</summary>
  private static bool CyclesBack(IrTypeDeclaration type) {
    var seen = new HashSet<IrTypeDeclaration>();
    for (var step = type.Nesting?.Outer; step is not null; step = step.Nesting?.Outer) {
      if (ReferenceEquals(step, type))
        return true;

      if (!seen.Add(step))
        return false;
    }

    return false;
  }

}
