using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The built-in functions of a <c>Variant</c> whose kind nothing proved (#1806). While the module is
/// analysed they keep it dynamic, so the typing framework sees the procedure and sends every call whose
/// arguments it proves to a typed clone, whose built-ins are the typed ones. Where no kind is proven
/// the argument is converted as cscript converts it: <c>CDbl</c> for the numeric functions, <c>CStr</c>
/// for the string functions, <c>CLng</c> for a count. <c>Int</c>, <c>Fix</c> and <c>Abs</c> keep the
/// kind of their argument; <c>Hex</c> takes the integer one rounds to. <c>Null</c> gives <c>Null</c>
/// where Microsoft's reference says a function returns it, and error 94 everywhere else.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>A string argument that may be <c>Null</c>, taken as <c>Empty</c>: the test that it was is added to <paramref name="nulls"/>, which <see cref="NullThrough"/> answers with <c>Null</c>.</summary>
  private VbaValue WithoutNull(VbaValue value, List<IrExpr> nulls) {
    if ((value.Tags & VbaTags.Null) == VbaTags.None)
      return value;
    var held = new IrLocalRef(this.Temporary(IrType.Variant, value.Expr));
    var isNull = new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(held), I32((int)IrVariantTag.Null));
    nulls.Add(isNull);
    return new(new IrConditional(isNull, new IrVariantOf(IrVariantTag.Empty, null), held), VbaType.Variant) { Tags = (value.Tags & ~VbaTags.Null) | VbaTags.Empty };
  }

  /// <summary>The result of a built-in that gives <c>Null</c> where one of its string arguments is <c>Null</c>.</summary>
  private VbaValue NullThrough(VbaValue result, List<IrExpr> nulls, int line) {
    var isNull = nulls.Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));
    return new(new IrConditional(isNull, new IrVariantOf(IrVariantTag.Null, null), this.Box(result, line)), VbaType.Variant) { Tags = VbaTags.Null | TagsOf(result) };
  }

  /// <summary>
  /// Whether <c>Int</c>, <c>Fix</c>, <c>Abs</c> or <c>Hex</c> of a value is that of the <c>Variant</c>
  /// helpers: a <c>Variant</c>, a <c>Currency</c> or a <c>Date</c>, whose kind they keep, or a
  /// <c>String</c> or <c>Boolean</c> that is a <c>Variant</c>'s - every value of a script, a clone's
  /// parameter - which they convert; a typed one of the classic dialect is a type mismatch.
  /// </summary>
  private bool KeepsKind(VbaValue value)
    => value.Type.IsVariant || value.Type.Kind is VbaKind.Currency or VbaKind.Date
      || (this.Script || value.IsVariant) && value.Type.Kind is VbaKind.String or VbaKind.Boolean;

  /// <summary>The name of a helper of a <c>Variant</c>, with the <c>C</c> of the one that knows <c>Currency</c> where the value may hold one.</summary>
  private static string VariantHelper(string name, VbaValue value) => (value.Tags & VbaTags.Currency) != VbaTags.None ? name + "C" : name;

  /// <summary><c>Int</c> or <c>Fix</c> of a <c>Variant</c>: of the kind it holds, an <c>Integer</c> for <c>Empty</c> and <c>Boolean</c>, a <c>Double</c> for a <c>String</c>.</summary>
  private VbaValue VariantWhole(VbaValue value, bool fix) {
    var tags = VbaTags.None;
    foreach (var tag in Each(value.Tags))
      tags |= tag switch {
        VbaTags.Empty or VbaTags.Boolean => VbaTags.Integer,
        VbaTags.String => VbaTags.Double,
        _ => tag
      };
    return new(this.HelperCall(VariantHelper("PlyVarInt", value), value.Expr, new IrConst(IrType.Bool, fix ? 1 : 0)), VbaType.Variant) { Tags = tags };
  }

  /// <summary><c>Abs</c> of a <c>Variant</c>: of the kind it holds, an <c>Integer</c> for <c>Empty</c> and <c>Boolean</c>, a <c>Double</c> for a <c>String</c>; the least <c>Integer</c> or <c>Long</c> promoted as its negation is, as Microsoft's cscript does (Wine's raises error 6).</summary>
  private VbaValue VariantAbs(VbaValue value) {
    var tags = VbaTags.None;
    foreach (var tag in Each(value.Tags))
      tags |= tag switch {
        VbaTags.Empty or VbaTags.Boolean => VbaTags.Integer,
        VbaTags.String => VbaTags.Double,
        VbaTags.Integer or VbaTags.Long or VbaTags.Date => NegationTags(tag),
        _ => tag
      };
    return new(this.HelperCall(VariantHelper("PlyVarAbs", value), value.Expr), VbaType.Variant) { Tags = tags };
  }

  /// <summary>
  /// <c>Round</c> of a <c>Variant</c> (#1967), as Microsoft's cscript gives it: a number of every kind
  /// keeps its kind, rounded to even, <c>Empty</c> is the <c>Integer</c> 0, a numeric string a
  /// <c>Double</c>, and <c>Null</c> is error 94.
  /// </summary>
  private VbaValue VariantRound(VbaValue value, VbaValue? places) {
    var tags = VbaTags.None;
    foreach (var tag in Each(value.Tags))
      tags |= tag switch { VbaTags.Null => VbaTags.None, VbaTags.Empty => VbaTags.Integer, VbaTags.String => VbaTags.Double, _ => tag };
    var digits = places is { } given ? this.HelperCall("PlyPlaces", given.Expr) : I32(0);
    var call = this.HelperCall(VariantHelper("PlyVarRound", value), value.Expr, digits, new IrConst(IrType.Bool, places is null ? 0 : 1));
    return new(call, VbaType.Variant) { Tags = tags == VbaTags.None ? VbaTags.Double : tags };
  }

  /// <summary>
  /// <c>String</c> of a <c>Variant</c> count or character (#1967), as Microsoft's cscript gives it: error
  /// 94 where either is <c>Null</c>, the first character of a string, of a number the character of the low
  /// byte of its code as an <c>Integer</c>.
  /// </summary>
  private VbaValue VariantString(VbaValue count, VbaValue filler, int line)
    => new(this.HelperCall("PlyVarString", this.Box(count, line), this.Box(filler, line)), VbaType.Variant) {
      Tags = VbaTags.String
    };

  /// <summary><c>Hex</c> of a <c>Variant</c>: the digits of the integer it holds in its width, a <c>Boolean</c> as an <c>Integer</c>, of any other number the <c>Long</c> it rounds to; <c>Null</c> for <c>Null</c>.</summary>
  private VbaValue VariantHex(VbaValue value)
    => new(this.HelperCall(VariantHelper("PlyVarHex", value), value.Expr), VbaType.Variant) { Tags = VbaTags.String | (value.Tags & VbaTags.Null) };

}
