using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The functions that are a step of a field (#4598): a step of the IR has a variable, a global or an element as its
/// target, so the frontends make <c>this.pos++</c> a call of a function that reads the field, adds one, stores the sum and
/// returns one of the two. C++ has the operator, so the call is written as it, <c>this-&gt;pos++</c>, and passes no
/// counted pointer. The module keeps the call: what orders its operands sees that it writes the field.
/// </summary>
internal static class CppFieldSteps {

  /// <summary>A step of a field of the object a function is given.</summary>
  /// <param name="Field">The field.</param>
  /// <param name="IsUp">Whether one is added; otherwise it is subtracted.</param>
  /// <param name="IsPostfix">Whether the value from before the step is returned, otherwise the new one.</param>
  /// <param name="Result">The type of the result: the one of the field, or <c>f64</c>.</param>
  public sealed record Step(IrField Field, bool IsUp, bool IsPostfix, IrType Result);

  /// <summary>The functions of a module whose calls are steps, by their names.</summary>
  /// <param name="module">The module as it is written.</param>
  public static IReadOnlyDictionary<string, Step> Of(IrModule module) {
    var steps = new Dictionary<string, Step>(StringComparer.Ordinal);
    foreach (var function in module.Functions)
      if (Of(function) is { } step)
        steps.Add(function.Name, step);
    if (steps.Count == 0)
      return steps;

    // g++ warns of a field that is given a step of itself, x = x++, though the order is the one of the IR (-Wsequence-point).
    var own = module.Functions.SelectMany(function => CppInPlace.Statements(function.Body).Concat(CppInPlace.Closures(function.Body).SelectMany(lambda => CppInPlace.Statements(lambda.Body)))).OfType<IrFieldStore>()
      .SelectMany(store => IrTree.Nodes(store.Value).OfType<IrCall>().Where(call => steps.TryGetValue(call.Function, out var step) && ReferenceEquals(step.Field, store.Field)))
      .Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
    foreach (var name in own)
      steps.Remove(name);
    return steps;
  }

  /// <summary>The functions nothing names any longer once their calls are steps: private ones that no function value and no start of the module names.</summary>
  /// <param name="module">The module.</param>
  /// <param name="steps">Its steps.</param>
  public static HashSet<string> Unnamed(IrModule module, IReadOnlyDictionary<string, Step> steps) {
    var named = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes))
      .OfType<IrFunctionRef>().Select(reference => reference.Function).ToHashSet(StringComparer.Ordinal);
    // One that nobody called before stays: it is what the module is about.
    var called = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCall>().Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
    return [.. module.Functions.Where(function => !function.IsPublic && function.Name != module.Initializer && steps.ContainsKey(function.Name) && called.Contains(function.Name) && !named.Contains(function.Name)).Select(function => function.Name)];
  }

  private static Step? Of(IrFunction function) {
    if (function is not { IsAsync: false, Parameters: [{ Type.IsObject: true, IsReference: false } owner] } || CppExceptions.IsException(owner.Type)
      || function.Body.Statements is not [
        IrDeclare { Local: var before, Initializer: IrFieldLoad { Target: IrLocalRef { Local: var read }, Field: var field } },
        IrDeclare { Local: var after, Initializer: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrLocalRef { Local: var left }, Right: IrConst one } sum },
        IrFieldStore { Target: IrLocalRef { Local: var written }, Field: var stored, Value: IrLocalRef { Local: var value } },
        IrReturn { Value: { } result }
      ])
      return null;

    // A field that became an integer (#4599) may give its number as the double it was.
    if ((result is IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type.IsInteger: true } whole } ? whole : result) is not IrLocalRef { Local: var returned })
      return null;

    var isStep = read == owner && written == owner && ReferenceEquals(field, stored) && before != after && left == before && value == after && (returned == before || returned == after)
      && field.Type is { IsEnum: false, IsVolatile: false } type && (type.IsInteger || type.IsFloat) && before.Type == type && after.Type == type && function.ReturnType == result.Type && one == CppCounters.One(type);
    return isStep ? new(field, sum.Op == IrBinaryOp.Add, returned == before, result.Type) : null;
  }

}
