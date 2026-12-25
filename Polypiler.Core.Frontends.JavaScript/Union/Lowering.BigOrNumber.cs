using System;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// Values that are BigInts and Numbers both (#3015), as an Array of BigInts a helper clears with the Number 0 holds: a closed union of
/// the IR (<see cref="IrType.Union"/>) of the BigInt and the Number each of its kinds joins to. A value goes in with the member of its
/// kind; an operator takes the member of its other operand's kind and throws node's TypeError where the value holds the other one, as
/// JavaScript throws it on a BigInt beside a Number; <c>typeof</c>, <c>String</c>, <c>Number</c> and <c>===</c> ask the tag.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The index of a member of a union.</summary>
  private static int MemberOf(IrType union, IrType member) {
    var members = union.UnionType!.Members;
    for (var index = 0; index < members.Count; ++index)
      if (members[index] == member)
        return index;

    throw new InvalidOperationException($"{member} is no member of {union}");
  }

  /// <summary>A value where its union is expected: a BigInt as the BigInt member, any other value as the Number member, which takes what a Number place takes.</summary>
  private IrExpr IntoUnion(Typed value, IrType union, Node node) {
    var parts = JsType.Of(union).Parts!.Value;
    var member = (value.Type.Kind == JsKind.BigInt ? parts.Big : parts.Number).Ir!;
    return new IrUnionOf(union, MemberOf(union, member), this.To(value, member, node));
  }

  /// <summary>
  /// A value of a union where one of its members is expected: the payload where it holds that member, node's TypeError of a BigInt beside a
  /// Number where it holds the other one. The type expected is the member or one that the member's kind converts to.
  /// </summary>
  private IrExpr FromUnion(Typed value, IrType type, Node node) {
    var union = value.Expr.Type;
    var wanted = type.IsBigInt || type.IsLong ? JsKind.BigInt : JsKind.Number;
    var parts = JsType.Of(union).Parts!.Value;
    var part = wanted == JsKind.BigInt ? parts.Big : parts.Number;
    if (!type.IsNumeric && !type.IsBigInt)
      throw this.Unsupported(node, $"{value.Type.Describe()} where {JsType.Spell(type)} is expected");

    var member = MemberOf(union, part.Ir!);
    var (once, again) = this.Bound(value.Expr);
    var taken = this.To(new Typed(new IrUnionValue(again, member) { IsTested = true }, part), type, node);
    return new IrConditional(IsMember(once, member), taken, this.Mixed(type));
  }

  /// <summary>
  /// <c>===</c> or <c>!==</c> of a BigInt or a Number and a value of either kind (#3015): the member of the other operand's kind compares as
  /// that kind compares, exactly, as a BigInt and as a double; the other member is never strictly equal to it (ECMA-262 §7.2.15).
  /// </summary>
  private IrExpr UnionIdentity(Operator op, Node left, Node right) {
    var unionFirst = types.Whole(left).IsBigOrNumber;
    var union = this.Evaluate(unionFirst ? left : right);
    var other = this.Evaluate(unionFirst ? right : left);
    if (other.Expr is not (IrConst or IrBigConst or IrLocalRef))
      throw this.Unsupported(unionFirst ? right : left, $"{OperatorText(op)} of a bigint or number and a value that is computed");

    var equal = op == Operator.StrictEquality;
    var compared = this.Split(union, member => {
      if (member.Type.Kind != other.Type.Kind)
        return new IrConst(IrType.Bool, equal ? 0 : 1);

      var type = member.Type.Kind == JsKind.BigInt ? IrType.BigInt : IrType.F64;
      return new IrBinary(equal ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, Convert(member.Expr, type), Convert(other.Expr, type));
    });
    return compared;
  }

  /// <summary>Whether a value of a union holds a member.</summary>
  private static IrBinary IsMember(IrExpr union, int member) => new(IrBinaryOp.Equal, new IrUnionTagOf(union), new IrConst(IrType.I32, member));

  /// <summary>A value of a union told apart by its member: what one function makes of each, the BigInt and the Number, a value of one type.</summary>
  private IrExpr Split(Typed value, Func<Typed, IrExpr> each) {
    var union = value.Expr.Type;
    var parts = JsType.Of(union).Parts!.Value;
    var big = MemberOf(union, parts.Big.Ir!);
    var number = MemberOf(union, parts.Number.Ir!);
    var (once, again) = this.Bound(value.Expr);
    return new IrConditional(IsMember(once, big), each(new Typed(new IrUnionValue(again, big) { IsTested = true }, parts.Big)),
      each(new Typed(new IrUnionValue(again, number) { IsTested = true }, parts.Number)));
  }

}
