using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Operator functions

  /// <summary>The functions Kotlin's binary operators call on a value of a class: <c>a + b</c> is <c>a.plus(b)</c>, <c>a &lt; b</c> is <c>a.compareTo(b) &lt; 0</c>.</summary>
  private static readonly Dictionary<string, string> _operatorFunctions = new(StringComparer.Ordinal) {
    ["+"] = "plus", ["-"] = "minus", ["*"] = "times", ["/"] = "div", ["%"] = "rem",
    ["<"] = "compareTo", ["<="] = "compareTo", [">"] = "compareTo", [">="] = "compareTo"
  };

  /// <summary>
  /// The member function of a name and a number of parameters that the class or interface of a type
  /// has, its own or inherited, for an operator to call; <see langword="null"/> where the type is no
  /// class of the module or has no such member. Overloads of as many parameters are refused, as the
  /// operator's operands would have to choose among them.
  /// </summary>
  private Signature? OperatorOf(IrType type, string name, int arity, KNode at) {
    if (!type.IsObject || this.ContainerOf(type) is not { } container || this.MethodsOf(container, name) is not { } overloads)
      return null;

    var fitting = overloads.Where(overload => overload.Parameters.Count == arity).ToList();
    return fitting.Count switch {
      0 => null,
      1 => fitting[0],
      _ => throw Refuse(KotlinFrontend.Function, at, $"the operator function '{name}' of '{container.Name}' overloaded by the types of its parameters is outside the imported subset")
    };
  }

  /// <summary>An operator function called on a receiver with lowered operands, each converted to its parameter's type; one that is not marked <c>operator</c> is refused, as kotlinc refuses it.</summary>
  private IrExpr OperatorCall(Signature function, IrExpr receiver, IReadOnlyList<IrExpr> operands, KNode at) {
    if (!function.Declaration.Modifiers.Contains("operator"))
      throw Refuse(KotlinFrontend.Function, at, $"the function '{function.Name}' of '{function.Owner.Name}' is not marked operator, which an operator needs to call it");

    return this.Invoke(function, receiver, [.. operands.Select((operand, index) => this.Coerce(operand, function.Parameters[index], at))], at);
  }

  /// <summary>The operands of an operator function, lowered in their order with the types of its parameters expected.</summary>
  private List<IrExpr> Operands(Signature function, IReadOnlyList<KExpression> operands)
    => [.. operands.Select((operand, index) => this.Coerce(this.Expression(operand, function.Parameters[index]), function.Parameters[index], operand))];

  /// <summary><c>a + b</c>, <c>a &lt; b</c> of a value of a class: its operator function, a comparison with the result of <c>compareTo</c>; <see langword="null"/> where the class has none.</summary>
  private IrExpr? OperatorBinary(IrExpr left, string op, KExpression right, KNode at) {
    if (!_operatorFunctions.TryGetValue(op, out var name) || this.OperatorOf(left.Type, name, 1, at) is not { } function)
      return null;

    var call = this.OperatorCall(function, left, this.Operands(function, [right]), at);
    if (name != "compareTo")
      return call;

    return call.Type == IrType.I32
      ? new IrBinary(Comparison(op), call, new IrConst(IrType.I32, 0))
      : throw Refuse(KotlinFrontend.Function, at, $"a compareTo that gives {this.An(call)}, where Kotlin's comparison needs an Int");
  }

  /// <summary><c>-a</c>, <c>+a</c>, <c>!a</c> of a value of a class: its <c>unaryMinus</c>, <c>unaryPlus</c> or <c>not</c>.</summary>
  private IrExpr OperatorUnary(KPrefix prefix, IrExpr operand) {
    var name = prefix.Operator switch { "-" => "unaryMinus", "+" => "unaryPlus", _ => "not" };
    return this.OperatorOf(operand.Type, name, 0, prefix) is { } function
      ? this.OperatorCall(function, operand, [], prefix)
      : throw Refuse(KotlinFrontend.Function, prefix, $"the operator '{prefix.Operator}' of {this.An(operand)}, whose class has no operator function {name}");
  }

  /// <summary>
  /// <c>a[i, j]</c> of a value of a class: its <c>operator fun get</c> with as many parameters as
  /// indices; <see langword="null"/> where it has none.
  /// </summary>
  private IrExpr? OperatorIndex(KIndex index, IrExpr receiver)
    => this.OperatorOf(receiver.Type, "get", 1 + index.Rest.Count, index) is { } get
      ? this.OperatorCall(get, receiver, this.Operands(get, [index.Index, .. index.Rest]), index)
      : null;

  /// <summary>
  /// <c>a[i, j] = v</c> and <c>a[i, j] += v</c> of a value of a class: its <c>operator fun set</c>;
  /// a compound assignment evaluates the receiver and the indices once, calls <c>get</c>, then the
  /// value and the operator, then <c>set</c>. Whether the class has a <c>set</c> of as many indices.
  /// </summary>
  private bool OperatorStore(KIndex index, IrExpr receiver, string? op, KAssignment assignment, List<IrStmt> into) {
    KExpression[] indices = [index.Index, .. index.Rest];
    if (this.OperatorOf(receiver.Type, "set", indices.Length + 1, index) is not { } set)
      return false;

    IrExpr stored;
    List<IrExpr> positions;
    if (op is null) {
      positions = this.Operands(set, indices);
      stored = this.Coerce(this.Expression(assignment.Value, set.Parameters[^1]), set.Parameters[^1], assignment.Value);
    } else {
      var get = this.OperatorOf(receiver.Type, "get", indices.Length, index)
        ?? throw Refuse(KotlinFrontend.Function, index, $"'{op}=' of an element of {this.An(receiver)}, whose class has a set but no get of {indices.Length} indices");
      receiver = this.Once(receiver, "receiver");
      positions = [.. this.Operands(set, indices).Select(position => this.Once(position, "index"))];
      var current = this.Once(this.OperatorCall(get, receiver, positions, index), "element");
      stored = this.Compound(op, current, assignment.Value, set.Parameters[^1], assignment);
    }

    this.Flush(into);
    into.Add(new IrExprStmt(this.OperatorCall(set, receiver, [.. positions, stored], index)));
    return true;
  }

  /// <summary>
  /// <c>a[i]++</c>, <c>--a[i]</c> of a value of a class: the receiver and the index once, <c>get</c>,
  /// the step, <c>set</c>; the value the element had for the postfix form, the one it has for the
  /// prefix form. Only an <c>Int</c> or <c>Long</c> element steps.
  /// </summary>
  private IrExpr? OperatorStep(KIndex index, IrExpr receiver, bool increment, bool postfix) {
    KExpression[] indices = [index.Index, .. index.Rest];
    if (this.OperatorOf(receiver.Type, "get", indices.Length, index) is not { } get)
      return null;

    var set = this.OperatorOf(receiver.Type, "set", indices.Length + 1, index)
      ?? throw Refuse(KotlinFrontend.Function, index, $"the step of an element of {this.An(receiver)}, whose class has a get but no set of {indices.Length} indices");
    receiver = this.Once(receiver, "receiver");
    var positions = this.Operands(get, indices).Select(position => this.Once(position, "index")).ToList();
    var old = this.Copy(this.OperatorCall(get, receiver, positions, index), "old");
    if (old.Type != IrType.I32 && old.Type != IrType.I64)
      throw Refuse(KotlinFrontend.Scalar, index, $"the step of an element of the type {this.Spelled(old)} is outside the imported subset");

    var next = this.Copy(this.Operator(old, increment ? "+" : "-", new IrConst(old.Type, 1), index), "next");
    this._pending.Add(new IrExprStmt(this.OperatorCall(set, receiver, [.. positions, next], index)));
    return postfix ? old : next;
  }

  /// <summary><c>a++</c>, <c>--a</c> of a variable of a class: <c>inc</c> or <c>dec</c> assigned to it, the value it had or the one it has; <see langword="null"/> where it is none.</summary>
  private IrExpr? OperatorStep(KName name, IrExpr place, bool increment, bool postfix) {
    if (!place.Type.IsObject)
      return null;

    var step = increment ? "inc" : "dec";
    var function = this.OperatorOf(place.Type, step, 0, name)
      ?? throw Refuse(KotlinFrontend.Function, name, $"the step of {this.An(place)}, whose class has no operator function {step}");
    var (_, store) = this.Place(name);
    var old = this.Copy(place, "old");
    var next = this.Copy(this.OperatorCall(function, old, [], name), "next");
    this._pending.Add(store(next));
    return postfix ? old : next;
  }

  /// <summary>
  /// <c>a += b</c> of a variable or property of a class: its <c>plusAssign</c>, called once, where
  /// the class has one; whether it has. A class without one is assigned <c>a + b</c> by the caller.
  /// </summary>
  private bool OperatorAssign(KAssignment assignment, string op, List<IrStmt> into) {
    if (assignment.Target is not (KName or KMember) || !_operatorFunctions.TryGetValue(op, out var name) || name == "compareTo")
      return false;

    if (this.ProbedType(assignment.Target) is not { IsObject: true } type
        || this.OperatorOf(type, name + "Assign", 1, assignment) is not { } function)
      return false;

    var target = this.Value(this.Expression(assignment.Target, null));
    var call = this.OperatorCall(function, target, this.Operands(function, [assignment.Value]), assignment);
    this.Flush(into);
    into.Add(new IrExprStmt(call));
    return true;
  }

  /// <summary><c>x in a</c> of a value of a class: its <c>operator fun contains</c>; <see langword="null"/> where the class has none.</summary>
  private IrExpr? OperatorContains(KExpression container, IrExpr value, KNode at) {
    if (container is KBinary { Operator: ".." or "..<" or "until" or "downTo" or "step" } range && !this.IsOfProgram(range)
        || this.ProbedType(container) is not { IsObject: true } type
        || this.OperatorOf(type, "contains", 1, at) is not { } function)
      return null;

    return this.OperatorCall(function, this.Value(this.Expression(container, null)), [value], at);
  }

  /// <summary><c>a(x)</c> of a value of a class: its <c>operator fun invoke</c>; <see langword="null"/> where the class has none.</summary>
  private IrExpr? OperatorInvoke(IrExpr callee, KCall call) {
    var arguments = call.Trailing is { } trailing ? [.. call.Arguments, trailing] : call.Arguments.ToList();
    return this.OperatorOf(callee.Type, "invoke", arguments.Count, call) is { } function
      ? this.OperatorCall(function, callee, this.Operands(function, arguments), call)
      : null;
  }

  /// <summary>The type of an expression, found by lowering it for nothing else; <see langword="null"/> where the lowering refuses it, which the lowering for its value then reports.</summary>
  private IrType? ProbedType(KExpression expression) {
    try {
      return this.Probe(() => this.Expression(expression, null)).Type;
    } catch (KotlinRefusal) {
      return null;
    }
  }

  /// <summary>The type of the receiver of a call as the call takes it, <see langword="null"/> where it is no value: that of <c>xs?.f()</c> holds a value here.</summary>
  private IrType? ProbedReceiver(KMember member) => this.ProbedType(member.Receiver) is { } type ? type.IsOptional ? type.Underlying : type : null;

  /// <summary>A value in a variable of its own, declared before the statement: unlike <see cref="Once"/>, also of a variable, whose later value it does not follow.</summary>
  private IrExpr Copy(IrExpr value, string name) {
    var temporary = this.NewLocal(name, value.Type);
    this._pending.Add(new IrDeclare(temporary, value));
    return new IrLocalRef(temporary);
  }

  #endregion

}
