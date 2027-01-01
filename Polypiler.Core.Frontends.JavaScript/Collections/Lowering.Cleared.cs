using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>Arrays whose elements a helper stores another kind into, which hold variants wherever they are held (#4159).</summary>
internal sealed partial class Lowering {

  /// <summary>
  /// An element of an Array of variants that is a string for certain (<see cref="TypeInference.StillStrings"/>): the string its variant
  /// holds. <see langword="null"/> for any other.
  /// </summary>
  private IrVariantValue? StringBefore(MemberExpression member) {
    if (this._taking.Contains(member) || !types.StillStrings(member) || types.Of(member.Object) is not { Kind: JsKind.Array, Element.IsDynamic: true })
      return null;

    this._taking.Add(member);
    try {
      return new IrVariantValue(this.Expression(member), IrVariantTag.String) { IsTested = true };
    } finally {
      this._taking.Remove(member);
    }
  }

  /// <summary>
  /// A new array or list of values of one kind as the array or list of variants a place expects, each value in a variant of its kind;
  /// <see langword="null"/> for any other value. One another place may hold is refused by the caller: a write through either would not be
  /// seen through the other.
  /// </summary>
  private IrExpr? IntoVariants(Typed value, IrType type, Node node) {
    var from = value.Expr.Type;
    if (type.Kind is not (IrTypeKind.Array or IrTypeKind.List) || type.Element != IrType.Variant || from.Kind is not (IrTypeKind.Array or IrTypeKind.List) || from.Element == IrType.Variant
        || value.Type is not { IsAbsent: false, IsPlain: true, Element: { IsHeld: true } element } || value.Expr is IrNull || !(this.IsFresh(node) || this.Splits(node)))
      return null;

    // A choice is the choice of the copies of its branches.
    if ((node, value.Expr) is (ConditionalExpression choice, IrConditional chosen))
      return new IrConditional(chosen.Condition, this.To(new Typed(chosen.WhenTrue, types.Of(choice.Consequent)), type, choice.Consequent),
        this.To(new Typed(chosen.WhenFalse, types.Of(choice.Alternate)), type, choice.Alternate));

    var array = from.IsArray ? value.Expr : ListOp(IrCollectionOp.ListCopyToArray, from, value.Expr);
    var boxed = this.Copy(array, IrType.Array(IrType.Variant), one => this.Boxed(new Typed(Read(one), element), node));
    return type.IsArray ? boxed : ListOp(IrCollectionOp.ListFromArray, type, boxed);
  }

  /// <summary>Whether an expression is <c>split</c> of a string, which makes a new Array.</summary>
  private bool Splits(Node node)
    => node is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "split" }, Object: var text } } && types.Of(text).Kind == JsKind.String;

}
