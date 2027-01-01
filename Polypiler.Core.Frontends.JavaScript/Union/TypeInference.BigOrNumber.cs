using System;
using System.Collections.Generic;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// The operators that are defined on a BigInt and on a Number alike (#4394), decided for a value that is either: the comparisons, which
/// go by the mathematical values, and the arithmetic of two such values, which is that of the kind both hold.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>The operands taken as one member of their union while an operator on the members is decided or lowered: neither is the union then.</summary>
  private readonly HashSet<(FunctionModel?, Node)> _held = [];

  /// <summary>Whether an operand is taken as one member of its union for now (<see cref="WithMembers{T}"/>).</summary>
  private bool IsHeldAsMember(Node node) => this._held.Contains((this._scope, node));

  /// <summary>What a function makes of an operator whose operands are taken as members of their unions; <see langword="null"/> leaves an operand as it is.</summary>
  public T WithMembers<T>(Node left, JsType? leftMember, Node right, JsType? rightMember, Func<T> make) {
    (FunctionModel?, Node) first = (this._scope, left), second = (this._scope, right);
    void Take((FunctionModel?, Node) key, JsType? member) {
      if (member is null)
        return;

      this._parts[key] = member;
      this._held.Add(key);
    }

    Take(first, leftMember);
    Take(second, rightMember);
    try {
      return make();
    } finally {
      foreach (var (key, member) in new[] { (first, leftMember), (second, rightMember) })
        if (member is not null) {
          this._parts.Remove(key);
          this._held.Remove(key);
        }
    }
  }

  /// <summary>
  /// An operator the tag of a BigInt or a Number decides, one branch per member; <see langword="null"/> for one that takes the member of
  /// its other operand's kind and throws where the value holds the other one.
  /// </summary>
  private Operation? DecideByTag(Operator op, Node left, JsType a, Node right, JsType b) {
    var both = a.IsBigOrNumber && b.IsBigOrNumber;
    var other = a.IsBigOrNumber ? b : a;
    if (op is Operator.Equality or Operator.Inequality or Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual
        || both && op is Operator.StrictEquality or Operator.StrictInequality)
      return new(both || other is { Kind: JsKind.BigInt or JsKind.Number or JsKind.String or JsKind.Boolean, IsAbsent: false } ? Plan.UnionTags : Plan.Invalid, JsType.Boolean, IrType.Bool);

    // A BigInt has no >>>: only two Numbers give a value, every other pair node's TypeError (ECMA-262 §6.1.6.2.11).
    if (op == Operator.UnsignedRightShift && (both || other is { Kind: JsKind.BigInt, IsAbsent: false }))
      return new(Plan.UnionTags, JsType.U32, IrType.U32);

    if (!both)
      return null;

    var (one, two) = (a.Parts!.Value, b.Parts!.Value);
    var big = this.WithMembers(left, one.Big, right, two.Big, () => this.Decide(op, left, right, Coercion.None));
    var number = this.WithMembers(left, one.Number, right, two.Number, () => this.Decide(op, left, right, Coercion.None));
    return big.Plan == Plan.Invalid || number.Plan == Plan.Invalid ? new(Plan.Invalid, JsType.Unknown) : new(Plan.UnionTags, JsType.Join(big.Result, number.Result));
  }

}
