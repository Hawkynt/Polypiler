using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The variables of a module whose values a call of a function of the file computes when the module loads, folded to constants
/// (#2754): <c>const TCB0 = buildTcb(false)</c> builds a table from the tables declared before it. The module evaluates its
/// declarations once, in source order (ECMA-262 §16.2), so where the call reads nothing but constants declared before it - tables
/// and numbers, or the values folded so before - changes none of them and returns a new array of numbers or strings, a number or a
/// string, its value is the one it has in every run, and the interpreter computes it within a budget of steps. The variable is
/// then a constant of that value; a call that does anything else keeps its initializer, and the checks of the module refuse it.
/// </summary>
internal static partial class ModuleState {

  /// <summary>The most steps a folded initializer may take.</summary>
  private const long FoldSteps = 20_000_000;

  /// <summary>
  /// The values of the variables whose initializers fold, by name; empty where none does. Only an initializer the module could not
  /// keep is folded: an array of a length only the call knows, and one that calls a function that reads or writes a variable of the
  /// module; one before it that reads nothing of the module is read as it holds its value from the start.
  /// </summary>
  /// <param name="state">The variables of the module, in source order.</param>
  /// <param name="lowering">The lowering, with the values of the variables the module's initializer assigns.</param>
  /// <param name="functions">The functions of the file and those the lowering made, by name.</param>
  public static Dictionary<string, object> Fold(IReadOnlyList<Variable> state, Lowering lowering, IReadOnlyDictionary<string, IrFunction> functions) {
    var folded = new Dictionary<string, object>(StringComparer.Ordinal);
    // The globals a folded initializer may read, each as it holds its value from the start: a constant of a static value, or a fold.
    var known = new Dictionary<IrGlobal, IrGlobal>(ReferenceEqualityComparer.Instance);
    var deferred = lowering.Deferred.ToDictionary(each => each.Variable, each => each);
    var readers = IrVerifier.GlobalsReached(new IrModule("", [.. functions.Values]));
    var read = GlobalsRead(functions.Values, lowering);
    var declared = state.ToDictionary(variable => variable.Name, variable => variable.Declaration.Start);
    foreach (var variable in state) {
      var global = variable.Global!;
      var (value, locals) = deferred.TryGetValue(variable, out var assigned) ? (assigned.Value, assigned.Locals) : (global.Initializer, []);
      if (value is null)
        continue;

      // One that reads a variable declared after it throws in JavaScript, also where a folded case label is all that reads it (#4129).
      if (IrTree.Nodes(value).OfType<IrCall>().Any(call => read.GetValueOrDefault(call.Function, []).Any(name => declared.GetValueOrDefault(name) > variable.Declaration.Start)))
        continue;

      var impure = IrTree.Nodes(value).OfType<IrCall>().Any(call => readers.GetValueOrDefault(call.Function, []).Count > 0);
      if (!impure && !lowering.Unsized.Contains(variable)) {
        if (variable.IsConstant && !deferred.ContainsKey(variable))
          known[global] = global;

        continue;
      }

      if (Evaluate(global, value, locals, known, functions) is { } result && Constant(global.Type, result) is { } constant) {
        folded[variable.Name] = result;
        known[global] = global with { Initializer = constant };
      }
    }

    return folded;
  }

  /// <summary>The value an initializer computes, or <see langword="null"/> where it does not fold.</summary>
  private static object? Evaluate(IrGlobal global, IrExpr value, IReadOnlyList<IrLocal> locals, Dictionary<IrGlobal, IrGlobal> known, IReadOnlyDictionary<string, IrFunction> functions) {
    // The functions the initializer reaches, and the globals it reads with what their initializers reach in turn.
    var reached = new Dictionary<string, IrFunction>(StringComparer.Ordinal);
    var included = new HashSet<IrGlobal>(ReferenceEqualityComparer.Instance);
    var pending = new Queue<IrExpr>();
    void Reach(IEnumerable<IrExpr> nodes) {
      foreach (var node in nodes) {
        if ((node switch { IrCall call => call.Function, IrFunctionRef reference => reference.Function, _ => null }) is { } called && !reached.ContainsKey(called)) {
          if (!functions.TryGetValue(called, out var function))
            throw new Unfoldable();

          reached[called] = function;
          foreach (var statement in function.Body.Statements)
            foreach (var inner in IrTree.Nodes(statement))
              pending.Enqueue(inner);
        }

        if (node is IrGlobalRef { Global: var read }) {
          if (!known.TryGetValue(read, out var held))
            throw new Unfoldable();

          if (included.Add(held) && held.Initializer is { } initializer)
            foreach (var inner in IrTree.Nodes(initializer))
              pending.Enqueue(inner);
        }
      }
    }

    try {
      Reach(IrTree.Nodes(value));
      while (pending.Count > 0)
        Reach([pending.Dequeue()]);

      var name = "$fold";
      while (reached.ContainsKey(name))
        name += "$";

      var bodies = reached.Values.Select(function => function with { Body = Retargeted(function.Body, known) }).ToList();
      var wrapper = new IrFunction(name, false, global.Type, [], locals, new IrBlock([new IrReturn(Retargeted(value, known))]));
      var globals = known.Values.Where(included.Contains).ToList();
      var tables = bodies.Prepend(wrapper).SelectMany(function => function.Body.Statements.SelectMany(IrTree.Nodes))
        .Concat(globals.SelectMany(each => each.Initializer is null ? [] : IrTree.Nodes(each.Initializer)))
        .OfType<IrConstRef>().Select(reference => reference.Constant).Distinct().ToList();
      var module = new IrModule("fold", [wrapper, .. bodies], tables) { Globals = globals };
      if (IrVerifier.Verify(module).Count > 0)
        return null;

      var result = IrInterpreter.Call(module, name, FoldSteps, out var after);
      // The call changes no global the module holds, and returns none of their values, which the constant would copy.
      var none = new IrFunction(name, false, IrType.Void, [], [], new IrBlock([]));
      IrInterpreter.Call(module with { Functions = [none, .. bodies] }, name, FoldSteps, out var before);
      return result is not null && after.All(each => Same(each.Value, before[each.Key]) && !Holds(each.Value, result)) ? result : null;
    } catch (Exception exception) when (exception is Unfoldable or IrException or IrBudgetException or ArgumentException or InvalidOperationException) {
      return null;
    }
  }

  /// <summary>Whether two values the interpreter gives are alike: arrays and lists of alike elements, or equal values.</summary>
  private static bool Same(object? first, object? second)
    => first is IList left && second is IList right ? left.Count == right.Count && Enumerable.Range(0, left.Count).All(index => Same(left[index], right[index])) : Equals(first, second);

  /// <summary>Whether a value of a global holds a folded value, or is it: the constant would be a copy where JavaScript has one array.</summary>
  private static bool Holds(object? held, object result)
    => ReferenceEquals(held, result) || held is IList items && items.Cast<object?>().Any(item => Holds(item, result));

  /// <summary>Thrown where an initializer reaches what does not fold.</summary>
  private sealed class Unfoldable : Exception;

  /// <summary>A block whose reads of globals read the globals a fold knows, as they hold their values; a write of one does not fold.</summary>
  private static IrBlock Retargeted(IrBlock block, Dictionary<IrGlobal, IrGlobal> known) => new([.. block.Statements.Select(statement => Retargeted(statement, known))]);

  private static IrStmt Retargeted(IrStmt statement, Dictionary<IrGlobal, IrGlobal> known) {
    if (statement is IrGlobalAssign)
      throw new Unfoldable();

    if (statement is IrBlock nested)
      return Retargeted(nested, known);

    return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => Retargeted(expression, known))], [.. IrTree.Blocks(statement).Select(block => Retargeted(block, known))]);
  }

  private static IrExpr Retargeted(IrExpr expression, Dictionary<IrGlobal, IrGlobal> known) {
    if (expression is IrGlobalRef reference)
      return known.TryGetValue(reference.Global, out var global) ? new IrGlobalRef(global) : throw new Unfoldable();

    if (expression is IrLambda lambda)
      return lambda with { Body = Retargeted(lambda.Body, known) };

    if (expression is IrBlockValue block)
      return new IrBlockValue(Retargeted(block.Body, known), Retargeted(block.Value, known));

    return IrTree.With(expression, [.. IrTree.Operands(expression).Select(operand => Retargeted(operand, known))]);
  }

  /// <summary>
  /// The constant of a folded value in the type of its variable: an array or a list of such constants, a number, a truth value or a
  /// string; <see langword="null"/> for any other.
  /// </summary>
  public static IrExpr? Constant(IrType type, object? value) {
    if (type.IsArray || type.IsList) {
      if (type.Element is not { } element || value is not IList items || type.IsArray && value is not Array)
        return null;

      var elements = new List<IrExpr>();
      foreach (var item in items)
        if (Constant(element, item) is { } constant)
          elements.Add(constant);
        else
          return null;

      return type.IsArray ? new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, elements) : new IrCollection(IrCollectionOp.ListOf, type, elements);
    }

    return Scalar(type, value);
  }

  private static IrExpr? Scalar(IrType type, object? value) => value switch {
    string text when type.IsString => new IrStrConst(text),
    bool truth when type.Kind == IrTypeKind.Bool => new IrConst(IrType.Bool, truth ? 1 : 0),
    double or float when type.IsFloat => new IrConst(type, IrOperators.Bits(type, Convert.ToDouble(value))),
    ulong large when type.IsInteger && !type.IsEnum => new IrConst(type, unchecked((long)large)),
    sbyte or byte or short or ushort or int or uint or long when type.IsInteger && !type.IsEnum => new IrConst(type, Convert.ToInt64(value)),
    _ => null
  };

}
