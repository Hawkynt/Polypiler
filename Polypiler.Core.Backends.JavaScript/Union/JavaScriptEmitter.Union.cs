using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.JavaScript.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

public static partial class JavaScriptEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// What <c>typeof</c> answers for every value of a member of a union: <c>number</c>, <c>bigint</c> for a
    /// BigInt and a 64-bit integer held as one, <c>string</c>, <c>boolean</c>, or <c>object</c> for a struct, an object (<c>null</c> included) and a
    /// 64-bit integer written as its halves; <see langword="null"/> for an optional member, whose missing
    /// value <c>typeof</c> cannot tell from another member's.
    /// </summary>
    private string? TypeofKind(IrType member) => member switch {
      { IsOptional: true } => null,
      { IsLong: true } => this.Halves ? "object" : "bigint",
      { IsBigInt: true } => "bigint",
      { IsNumeric: true } => "number",
      { Kind: IrTypeKind.Bool } => "boolean",
      { IsString: true } => "string",
      _ => "object"
    };

    /// <summary>
    /// What <c>typeof</c> answers for each member of a union, where it tells every member apart, so that
    /// a value of the union is the member's own value; <see langword="null"/> where two members share an
    /// answer or one is optional, so that a value is the pair <c>[tag, payload]</c> of the dynamic type.
    /// </summary>
    private IReadOnlyList<string>? Kinds(IrUnionType union) {
      var kinds = union.Members.Select(this.TypeofKind).ToList();
      return kinds.All(kind => kind is not null) && kinds.Distinct().Count() == kinds.Count ? [.. kinds.OfType<string>()] : null;
    }

    private static JsArray KindList(IReadOnlyList<string> kinds) => new([.. kinds.Select(kind => (JsExpression)new JsString(kind))]);

    /// <summary>
    /// The nodes of the closed tagged unions (#1598): where <c>typeof</c> tells the members apart, a value
    /// is the member's own value, its tag the index of its <c>typeof</c> (<c>$unionTag</c>) and an
    /// untested payload checked by <c>$union</c>; otherwise a value is <c>[tag, payload]</c>, its tag the
    /// first element and an untested payload checked by <c>$variant</c>. Both throw the
    /// <c>InvalidCastError</c> on another member, as the IR traps with <c>InvalidCast</c>.
    /// </summary>
    private (JsExpression Node, bool Atomic) Union(IrExpr expression) {
      var union = expression switch {
        IrUnionOf made => made.Union.UnionType!,
        IrUnionTagOf tag => tag.Value.Type.UnionType!,
        _ => ((IrUnionValue)expression).Value.Type.UnionType!
      };
      var kinds = this.Kinds(union);
      switch (expression) {
        case IrUnionOf made when kinds is not null:
          return (this.Value(made.Value), made.Value is not IrConditional);
        case IrUnionOf made:
          return (new JsArray([Number(made.Member), this.Value(made.Value)]), true);
        case IrUnionTagOf tag when kinds is not null:
          return (this.Helper("$unionTag", [this.Text(tag.Value), KindList(kinds)]), true);
        case IrUnionTagOf tag:
          return (new JsIndex(this.Operand(tag.Value), Number(0)), true);
        case IrUnionValue { IsTested: true } value when kinds is not null:
          return this.Expression(value.Value);
        case IrUnionValue { IsTested: true } value:
          return (new JsIndex(this.Operand(value.Value), Number(1)), true);
        case IrUnionValue value when kinds is not null:
          return (this.Helper("$union", [this.Text(value.Value), KindList(kinds), Number(value.Member)]), true);
        default:
          var untested = (IrUnionValue)expression;
          return (this.Helper("$variant", [this.Text(untested.Value), Number(untested.Member)]), true);
      }
    }

    /// <summary>
    /// The comparison of two values of a union: <c>===</c> of the members' own values, which differ in
    /// their <c>typeof</c> where the member does; <c>$unionEq</c> of two pairs. A union with a struct
    /// member, or a 64-bit integer written as its halves, has no form: both would be compared by identity.
    /// </summary>
    private (JsExpression Node, bool Atomic) UnionEquals(IrBinary binary) {
      var union = binary.Left.Type.UnionType!;
      if (union.Members.Any(member => (member.Underlying ?? member).IsStruct || (member.Underlying ?? member).IsLong && this.Halves)) {
        var what = $"== of {union}";
        if (this._refused.Add(what))
          this._problems.Add(InexpressibleDescriptor.At($"'{what}' cannot be expressed in JavaScript profile '{this._profile.LevelName}'"));
        return (new JsBoolean(false), true);
      }

      JsExpression equal = this.Kinds(union) is not null
        ? Infix(this.Operand(binary.Left), "===", this.Operand(binary.Right))
        : this.Helper("$unionEq", binary.Left, binary.Right);
      return binary.Op == IrBinaryOp.Equal ? (equal, equal is JsCall) : (new JsUnary("!", JavaScriptEmitter.Operand((equal, equal is JsCall))), false);
    }

    /// <summary>A union as the header of a function states it: its members' types where <c>typeof</c> tells them apart, else the pair.</summary>
    private string DescribeUnion(IrUnionType union)
      => this.Kinds(union) is not null ? string.Join(" | ", union.Members.Select(this.Describe)) : "[tag, value]";

  }

}
