using System;
using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// Whether a write of an element of an Array the function makes stays inside its length (#2431). JavaScript grows an Array
/// that is written past its length, so an Array a write of which is not proven inside is a list. Proven inside are an index
/// that is a literal below the length, and the counter of a <c>for</c> loop from a non-negative literal up to below a literal
/// no greater than the length, to below the length of the Array itself, or to below the variable the Array was made as long as.
/// A copy the function makes - <c>a.slice()</c>, <c>Array.from(a)</c> - is of the length of what it copies, unknown but to that
/// length (#2513). An Array the function does not make - a parameter, a result - is not decided here.
/// </summary>
internal static class Bounds {

  /// <summary>Whether the store into an element of the array is proven inside it, or the array is not one the function makes.</summary>
  public static bool Inside(FunctionModel model, Variable array, AssignmentExpression store)
    => array.IsParameter || Inside(model, [.. model.Flows.Where(flow => flow.Kind == FlowKind.Assign && flow.Target == array).Select(flow => flow.Node)], store,
      measured => measured is Identifier name && model.Bindings.GetValueOrDefault(name) == array);

  /// <summary>
  /// Whether the store into an element of the array is proven inside it, given every value the array is made as - which for the
  /// Array a field holds are the values every function of its class stores into the field (#2482) - and which expressions read it.
  /// </summary>
  public static bool Inside(FunctionModel model, List<Node> made, AssignmentExpression store, Func<Expression, bool> isArray) {
    if (store.Left is not MemberExpression { Computed: true, Property: var index })
      return true;

    // null or undefined makes no Array: a store into one throws, and only the Arrays the place holds bound the write (#2634).
    made = [.. made.Where(node => !Absent(model, node))];
    if (made.Count == 0 || !made.TrueForAll(node => node is ArrayExpression or NewExpression { Callee: Identifier { Name: "Array" } } || Copied(node) is not null))
      return true;

    // A copy is as long as what it copies: a loop up to its length proves the write as well.
    var measuredArray = isArray;
    isArray = measured => measuredArray(measured) || (measured is Identifier source && model.Bindings.GetValueOrDefault(source) is Variable copied && Unchanged(model, copied)
      && made.Exists(node => Copied(node) is Identifier original && model.Bindings.GetValueOrDefault(original) == copied));

    if (made.Exists(node => node is ArrayExpression literal && literal.Elements.Any(element => element is null or SpreadElement)))
      return true;

    // The length every making gives: a literal count, or the variable new Array(n) is given.
    var lengths = made.Select<Node, (double? Count, Variable? Name)>(node => node switch {
      ArrayExpression literal => (literal.Elements.Count, null),
      NewExpression { Arguments: [NumericLiteral { Value: var count }] } => (count, null),
      NewExpression { Arguments: [Identifier size] } when model.Bindings.GetValueOrDefault(size) is Variable sized && Unchanged(model, sized) => (null, sized),
      NewExpression { Arguments: [] } => (0, null),
      _ => (null, null)
    }).ToList();
    // A making of no known length leaves no bound but the length of the Array itself.
    var least = lengths.All(length => length.Count is not null) ? lengths.Min(length => length.Count) : null;
    var named = lengths.Select(length => length.Name).Distinct().ToList() is [{ } only] && lengths.TrueForAll(length => length.Name == only) ? only : null;
    if (index is NumericLiteral { Value: var at })
      return least is { } bound && at >= 0 && at < bound;

    // A counter read after its loop holds the bound there, which is no index inside (#3685).
    if (index is not Identifier counted || model.Bindings.GetValueOrDefault(counted) is not Variable { Outlives: false } counter)
      return false;

    // A counter stepped by more than one still tests every value it reaches against the bound first (#3196).
    foreach (var loop in model.Counters.Values)
      if (loop.Variable == counter && loop is { Up: true, Start: NumericLiteral { Value: >= 0 } })
        return loop.Bound switch {
          NumericLiteral { Value: var limit } => least is { } bound && (loop.Inclusive ? limit < bound : limit <= bound),
          MemberExpression { Computed: false, Object: var measured, Property: Identifier { Name: "length" } } when !loop.Inclusive => isArray(measured),
          Identifier size when !loop.Inclusive => named is not null && model.Bindings.GetValueOrDefault(size) == named,
          _ => false
        };

    return false;
  }

  /// <summary>Whether a value is <c>null</c>, <c>void</c> of a literal or the global <c>undefined</c>.</summary>
  private static bool Absent(FunctionModel model, Node node) => node switch {
    NullLiteral => true,
    UnaryExpression { Operator: Operator.Void, Argument: Literal } => true,
    Identifier { Name: "undefined" } name => !model.Bindings.ContainsKey(name),
    _ => false
  };

  /// <summary>What a copy copies - <c>a.slice()</c>, <c>a.slice(0)</c>, <c>Array.from(a)</c> - or <see langword="null"/> for anything else.</summary>
  private static Expression? Copied(Node node) => node switch {
    CallExpression { Callee: MemberExpression { Computed: false, Object: var source, Property: Identifier { Name: "slice" } }, Arguments: [] or [NumericLiteral { Value: 0 }] } => source,
    CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Array" }, Property: Identifier { Name: "from" } }, Arguments: [Expression source and not SpreadElement] } => source,
    _ => null
  };

  /// <summary>Whether a variable keeps its first value: a constant, or a parameter the function never writes.</summary>
  private static bool Unchanged(FunctionModel model, Variable variable)
    => variable.IsConstant || variable.IsParameter && !model.Flows.Exists(flow => flow.Target == variable && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step);

}
