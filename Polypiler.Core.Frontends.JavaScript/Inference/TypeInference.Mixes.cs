using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// Whether the values that reach an operand decide that it is a BigInt or a Number (#4387). An operator between the two throws a
/// TypeError for certain (ECMA-262 §13.15.3) only then: a 64-bit integer JSDoc states may be a Number where the code runs, and a
/// parameter nothing is stated for may be anything a caller from outside passes. What is not proven here stays refused.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>Whether an operator on a BigInt and a Number throws for certain: the values decide the kind of both operands, whose types are the two, present.</summary>
  private bool MixesByValue(Node left, JsType leftType, Node right, JsType rightType)
    => this._scope is { } model && (leftType, rightType) is ( { Kind: JsKind.BigInt, IsAbsent: false }, { Kind: JsKind.Number, IsAbsent: false }) or ( { Kind: JsKind.Number, IsAbsent: false }, { Kind: JsKind.BigInt, IsAbsent: false })
      && this.DecidedBy(model, left, leftType.Kind, []) && this.DecidedBy(model, right, rightType.Kind, []);

  /// <summary>
  /// Whether an expression of a function is of a kind by its values. A variable or a function met again on the way to itself adds no
  /// value of its own.
  /// </summary>
  private bool DecidedBy(FunctionModel model, Node node, JsKind kind, HashSet<object> open) => node switch {
    BigIntLiteral => kind == JsKind.BigInt,
    NumericLiteral => kind == JsKind.Number,
    UnaryExpression { Operator: Operator.UnaryPlus } => kind == JsKind.Number,
    UnaryExpression { Operator: Operator.UnaryNegation or Operator.BitwiseNot, Argument: var argument } => this.DecidedBy(model, argument, kind, open),
    // Both operands are of one kind, or the operator throws before there is a value.
    BinaryExpression { Operator: Operator.UnsignedRightShift } => kind == JsKind.Number,
    BinaryExpression { Left: var left, Right: var right } binary when IsArithmetic(binary.Operator) => this.DecidedBy(model, left, kind, open) || this.DecidedBy(model, right, kind, open),
    ConditionalExpression { Consequent: var consequent, Alternate: var alternate } => this.DecidedBy(model, consequent, kind, open) && this.DecidedBy(model, alternate, kind, open),
    CallExpression call when this._binders[model].Builtin(call) is { } name => name is "BigInt" or "BigInt.asIntN" or "BigInt.asUintN" ? kind == JsKind.BigInt : kind == JsKind.Number && (name == "Number" || name.StartsWith("Math.", System.StringComparison.Ordinal)),
    CallExpression { Callee: Identifier } call => this.ReturnsDecided(model, call, kind, open),
    Identifier name when model.Bindings.GetValueOrDefault(name) is Variable variable => this.HoldsDecided(variable, kind, open),
    _ => false
  };

  /// <summary>The operators that throw on a BigInt beside a Number, and give a value of the kind of their operands otherwise.</summary>
  private static bool IsArithmetic(Operator op)
    => op is Operator.Addition or Operator.Subtraction or Operator.Multiplication or Operator.Division or Operator.Remainder or Operator.Exponentiation
      or Operator.BitwiseOr or Operator.BitwiseXor or Operator.BitwiseAnd or Operator.LeftShift or Operator.RightShift or Operator.UnsignedRightShift;

  /// <summary>Whether every <c>return</c> of the function a call names gives a value of a kind.</summary>
  private bool ReturnsDecided(FunctionModel model, CallExpression call, JsKind kind, HashSet<object> open) {
    if (model.Flows.Find(flow => flow.Kind == FlowKind.Argument && ReferenceEquals(flow.Source, call))?.Callee is not { } callee) {
      // A call without an argument has no flow: its function is among those the body calls, by the name it is called with.
      if (call.Callee is not Identifier { Name: var name } identifier || model.Bindings.ContainsKey(identifier) || model.Callees.Find(candidate => candidate.Class is null && !candidate.IsNested && candidate.Name == name) is not { } named)
        return false;

      callee = named;
    }

    var called = this.ModelOf(callee);
    if (!open.Add(called))
      return true;

    var returns = called.Flows.Where(flow => flow.Kind == FlowKind.Return).ToList();
    return returns.Count > 0 && returns.TrueForAll(flow => (flow.Node is ReturnStatement { Argument: var value } ? value : flow.Node) is { } given && this.DecidedBy(called, given, kind, open));
  }

  /// <summary>
  /// Whether every value that reaches a variable is of a kind. A compound assignment or a step keeps the kind or throws. A Number
  /// JSDoc states is one; a parameter of a function only the file calls is what the calls pass.
  /// </summary>
  private bool HoldsDecided(Variable variable, JsKind kind, HashSet<object> open) {
    if (!open.Add(variable))
      return true;

    if (kind == JsKind.Number && variable.Declared is { Kind: JsKind.Number, IsAbsent: false })
      return true;

    if (variable.IsUninitialized || variable.Default is not null || variable.Computed is not null || this._defaultedLongs.Contains(variable))
      return false;

    var models = this._models.Values.Append(this.Initializers).ToList();
    var written = models.SelectMany(model => model.Flows.Where(flow => flow.Target == variable).Select(flow => (Model: model, Flow: flow))).ToList();
    if (variable.IsParameter) {
      var owner = models.Find(model => model.Parameters.Contains(variable));
      if (owner is null || owner.IsPublic || owner.Candidate.Class is not null || owner.Candidate.IsNested || models.Exists(model => model.FunctionValues.ContainsValue(owner.Candidate)))
        return false;

      var index = owner.Parameters.IndexOf(variable);
      var passed = models.SelectMany(model => model.Flows.Where(flow => flow.Kind == FlowKind.Argument && flow.Callee == owner.Candidate && flow.Index == index).Select(flow => (Model: model, Flow: flow))).ToList();
      if (passed.Count == 0)
        return false;

      written.AddRange(passed);
    }

    return written.Count > 0 && written.TrueForAll(entry => entry.Flow.Kind switch {
      FlowKind.Compound or FlowKind.Step => true,
      FlowKind.Assign or FlowKind.Argument => !entry.Flow.Missing && this.DecidedBy(entry.Model, entry.Flow.Node, kind, open),
      _ => false
    });
  }

}
