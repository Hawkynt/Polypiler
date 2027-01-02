using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.Frontends.JavaScript.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// Values the inference cannot give one kind (#1593): a place that numbers, truth values, strings,
/// <c>null</c> and <c>undefined</c> reach together holds a <c>variant</c>, and an operator on one is a
/// call of a helper of JavaScript's semantics table (<see cref="JsHelpers"/>), which the shared
/// de-dynamicization narrows where the values prove one kind after all. A value goes into a variant
/// with the tag of its kind and comes out of one as ECMA-262's conversions make it: <c>ToNumber</c>,
/// <c>ToString</c> and <c>ToBoolean</c>.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The helpers of the table the lowered functions call, which the module carries.</summary>
  public HashSet<string> Helpers { get; } = [];

  /// <summary>A call of a helper of the table.</summary>
  private IrExpr Helper(string name, IrType type, params IrExpr[] arguments) {
    this.Helpers.Add(name);
    return new IrCall(name, type, arguments);
  }

  /// <summary>A value as a variant: a number with the tag of a double, a truth value, a string and the absent values with their own.</summary>
  private IrExpr Boxed(Typed value, Node node) {
    var expr = value.Expr;
    var type = expr.Type;
    if (type == IrType.Variant)
      return expr;

    if (expr is IrNull { Type.Kind: IrTypeKind.Void })
      return Missing(value.Type);

    // A call of a function that returns nothing is undefined, but the call has to run: the IR has no expression for both.
    if (type == IrType.Void)
      throw this.Unsupported(node, $"the undefined of {types.Text(node)} inside an expression");

    // A BigInt or a Number (#3015) goes in by its tag: the member it holds as that kind's own (#4184).
    if (value.Type.IsBigOrNumber && type.UnionType is not null)
      return this.Split(value, part => this.Boxed(part, node));

    if (HoldsBoth(type)) {
      // An optional of both missing values says which one it holds (#2029).
      var (held, test) = this.Bound(expr);
      return new IrConditional(IsNull(held), new IrVariantOf(IrVariantTag.Null, null),
        new IrConditional(new IrIsNone(test), new IrVariantOf(IrVariantTag.Undefined, null), this.Boxed(new Typed(new IrUnwrap(test) { IsTested = true }, value.Type.Present), node)));
    }

    // A string both reach is a reference with one null: it no longer says which it holds.
    if (value.Type is { MayBeNull: true, MayBeUndefined: true })
      throw this.Refuse(node, JavaScriptFrontend.MixedKindsDescriptor, $"'{types.Text(node)}' holds both null and undefined");

    if (type.IsOptional) {
      // A scalar that one absent value may reach: that value where it is absent, the scalar where it is present.
      var (first, again) = this.Bound(expr);
      return new IrConditional(new IrIsNone(first), Missing(value.Type), this.Boxed(new Typed(new IrUnwrap(again) { IsTested = true }, value.Type.Present), node));
    }

    if (type.IsString && value.Type.MayBeNull) {
      var (first, again) = this.Bound(expr);
      return new IrConditional(new IrIsNull(first), Missing(value.Type), new IrVariantOf(IrVariantTag.String, again));
    }

    // What is left is a value a variant holds that is present: a truth value, a number, a BigInt (#4184) or a string.
    return value.Type.Kind switch {
      JsKind.Boolean => new IrVariantOf(IrVariantTag.Bool, expr),
      JsKind.Number => new IrVariantOf(IrVariantTag.F64, Convert(expr, IrType.F64)),
      JsKind.BigInt => new IrVariantOf(IrVariantTag.BigInt, Convert(expr, IrType.BigInt)),
      _ => new IrVariantOf(IrVariantTag.String, expr)
    };
  }

  /// <summary>The absent value of a type as a variant: <c>null</c> where only it reaches, <c>undefined</c> otherwise.</summary>
  private static IrVariantOf Missing(JsType type) => new(type.MayBeNull && !type.MayBeUndefined ? IrVariantTag.Null : IrVariantTag.Undefined, null);

  /// <summary>A variant where a value of a type of the IR is expected, as ECMA-262 converts it: <c>ToNumber</c>, <c>ToString</c>, <c>ToBoolean</c>.</summary>
  private IrExpr Unboxed(IrExpr variant, IrType type, Node node) {
    if (type == IrType.Bool)
      return this.Helper(JsHelpers.Truthy, IrType.Bool, variant);

    if (type.IsString)
      return this.Helper(JsHelpers.ToString, IrType.String, variant);

    return type == IrType.F64 ? this.Helper(JsHelpers.ToNumber, IrType.F64, variant)
      : throw this.Unsupported(node, $"a variant where {JsType.Spell(type)} is expected");
  }

  /// <summary>A binary operator the table computes: <c>+</c> gives a variant, the arithmetic a double, the bitwise operators an integer and the comparisons a truth value.</summary>
  private IrExpr DynamicBinary(Operator op, Node left, Node right) {
    var a = this.Boxed(this.Evaluate(left), left);
    var b = this.Boxed(this.Evaluate(right), right);
    IrExpr Code(int code) => new IrConst(IrType.I32, code);
    // Beside a value that may be a BigInt the arithmetic and bitwise operators give a variant, which holds the BigInt of two (#4184).
    if (types.Of(left).MayHoldBig || types.Of(right).MayHoldBig) {
      switch (op) {
        case Operator.Subtraction or Operator.Multiplication or Operator.Division or Operator.Remainder or Operator.Exponentiation:
          return this.Helper(JsHelpers.BigArithmetic, IrType.Variant, Code(op switch {
            Operator.Subtraction => 0,
            Operator.Multiplication => 1,
            Operator.Division => 2,
            Operator.Remainder => 3,
            _ => 4
          }), a, b);
        case Operator.BitwiseAnd or Operator.BitwiseOr or Operator.BitwiseXor or Operator.LeftShift or Operator.RightShift:
          return this.Helper(JsHelpers.BigBits, IrType.Variant, Code(op switch {
            Operator.BitwiseAnd => 0,
            Operator.BitwiseOr => 1,
            Operator.BitwiseXor => 2,
            Operator.LeftShift => 3,
            _ => 4
          }), a, b);
      }
    }

    return op switch {
      Operator.Addition => this.Helper(JsHelpers.Add, IrType.Variant, a, b),
      Operator.Subtraction => this.Helper(JsHelpers.Arithmetic, IrType.F64, Code(0), a, b),
      Operator.Multiplication => this.Helper(JsHelpers.Arithmetic, IrType.F64, Code(1), a, b),
      Operator.Division => this.Helper(JsHelpers.Arithmetic, IrType.F64, Code(2), a, b),
      Operator.Remainder => this.Helper(JsHelpers.Arithmetic, IrType.F64, Code(3), a, b),
      Operator.Exponentiation => this.Helper(JsHelpers.Arithmetic, IrType.F64, Code(4), a, b),
      Operator.BitwiseAnd => this.Bits(0, a, b, IrType.I32),
      Operator.BitwiseOr => this.Bits(1, a, b, IrType.I32),
      Operator.BitwiseXor => this.Bits(2, a, b, IrType.I32),
      Operator.LeftShift => this.Bits(3, a, b, IrType.I32),
      Operator.RightShift => this.Bits(4, a, b, IrType.I32),
      Operator.UnsignedRightShift => this.Bits(5, a, b, IrType.U32),
      Operator.LessThan => this.Helper(JsHelpers.Compare, IrType.Bool, Code(0), a, b),
      Operator.LessThanOrEqual => this.Helper(JsHelpers.Compare, IrType.Bool, Code(1), a, b),
      Operator.GreaterThan => this.Helper(JsHelpers.Compare, IrType.Bool, Code(2), a, b),
      Operator.GreaterThanOrEqual => this.Helper(JsHelpers.Compare, IrType.Bool, Code(3), a, b),
      Operator.Equality => this.Helper(JsHelpers.Equality, IrType.Bool, Code(0), a, b),
      Operator.Inequality => this.Helper(JsHelpers.Equality, IrType.Bool, Code(1), a, b),
      Operator.StrictEquality => this.Helper(JsHelpers.Equality, IrType.Bool, Code(2), a, b),
      _ => this.Helper(JsHelpers.Equality, IrType.Bool, Code(3), a, b)
    };
  }

  /// <summary>
  /// <c>Number.isNaN</c> and the other tests of a number on a value that may be none: false for a
  /// value of another kind, the test of the number a variant holds where its tag is that of a double.
  /// </summary>
  private IrExpr NumberTest(JavaScriptFloatMember member, Typed value, Node argument) {
    var no = new IrConst(IrType.Bool, 0);
    if (value.Expr.Type != IrType.Variant)
      return IrTree.Nodes(Given(value.Expr)).Any(part => part is IrCall or IrStep or IrMethodCall or IrNew or IrBind)
        ? throw this.Unsupported(argument, $"{member.Name} of {value.Type.Describe()} with an effect")
        : this.Behind(value.Expr, no);

    var held = new IrLocal($"$t{this._locals.Count}", IrType.Variant);
    this._locals.Add(held);
    this._bound.Add(held);
    var number = new IrVariantValue(new IrLocalRef(held), IrVariantTag.F64) { IsTested = true };
    // The payload of a temporary is read without an effect, which every test takes.
    var test = member.Lower([number])!;
    var isNumber = new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrBind(held, value.Expr)), new IrConst(IrType.I32, (int)IrVariantTag.F64));
    return new IrBinary(IrBinaryOp.LogicalAnd, isNumber, test);
  }

  /// <summary>A bitwise operator of the table, whose double is the 32-bit integer ToInt32 or ToUint32 made: that integer exactly.</summary>
  private IrExpr Bits(int code, IrExpr left, IrExpr right, IrType type)
    => new IrConvert(type, this.Helper(JsHelpers.Bits, IrType.F64, new IrConst(IrType.I32, code), left, right), IrConversion.Saturate);

}
