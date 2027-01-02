using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  // perl computes with integers wherever both operands are whole numbers, and an integer has one zero: `0.0 * -1.0`, `-0.0 * 2.0` and
  // the negation of a 0 that was part of a sum before are all +0 (perlop, "Integer Arithmetic"; pp_multiply and pp_negate). A zero is
  // false, so `|| ...` behind the value puts the right one in its place and costs the other values one test (#4284).
  private sealed partial class Writer {

    /// <summary>The negations and products whose zero may have either sign, as nothing reads it.</summary>
    private readonly HashSet<IrExpr> _unseenZeros = new(ReferenceEqualityComparer.Instance);

    private void FindUnseenZeros(IrModule module) {
      foreach (var function in module.Functions)
        this._unseenZeros.UnionWith(PerlZeroSigns.Unseen(function.Body));
    }

    /// <summary>A negated float.</summary>
    /// <param name="unary">The negation.</param>
    /// <param name="operand">The Perl text of its operand.</param>
    private string EmitFloatNegation(IrUnary unary, string operand) {
      if (this._unseenZeros.Contains(unary) || this.IsNoZero(unary.Operand))
        return $"-({operand})";
      if (this.HasPlusZero(unary.Operand))
        return $"-({operand} || 0.0)";
      // The sine of a zero is that zero as a double.
      return IsPlainNumber(operand) ? $"-({operand} || sin({operand}))" : $"do {{ my $_z = {operand}; -($_z || sin($_z)) }}";
    }

    /// <summary>The product of two floats.</summary>
    /// <param name="product">The product.</param>
    /// <param name="left">The Perl text of its left operand.</param>
    /// <param name="right">The Perl text of its right operand.</param>
    /// <param name="compute">The product of two texts.</param>
    private string EmitFloatProduct(IrBinary product, string left, string right, Func<string, string, string> compute) {
      if (this._unseenZeros.Contains(product) || this.KeepsItsZero(product.Left, product.Right))
        return compute(left, right);
      if ((IsNegativeConstant(product.Left) && this.HasPlusZero(product.Right)) || (IsNegativeConstant(product.Right) && this.HasPlusZero(product.Left)))
        return $"({compute(left, right)} || -0.0)";

      var zero = this.HelperCall(PerlHelpers.FloatZeroOfProduct);
      return IsRepeated(left) && IsRepeated(right) ? $"({compute(left, right)} || {zero}({left}, {right}))" : BindBinary(left, right, $"{compute("$_l", "$_r")} || {zero}($_l, $_r)");
    }

    /// <summary>Whether a factor is written twice rather than held in a lexical: a plain number, or an integer variable made a double.</summary>
    private static bool IsRepeated(string text) => IsPlainNumber(text) || (text.StartsWith('(') && text.EndsWith(" + 0.0)", StringComparison.Ordinal) && IsPlainNumber(text[1..^7]));

    /// <summary>Whether perl gives a product its zero as IEEE 754 does: it is no zero, it is +0, or perl computes it with doubles.</summary>
    private bool KeepsItsZero(IrExpr left, IrExpr right)
      => HasFraction(left) || HasFraction(right)
        || (this.IsNoZero(left) && this.IsNoZero(right))
        || (this.IsNotNegative(left) && this.IsNotNegative(right))
        || (this.IsPositive(left) && this.HasPlusZero(right)) || (this.IsPositive(right) && this.HasPlusZero(left))
        || (left is IrLocalRef { Local: var one } && right is IrLocalRef { Local: var other } && one == other);

    /// <summary>The value of a float that is a constant, one of the module among them.</summary>
    private static double? Constant(IrExpr value) => value switch {
      IrConst { Type.IsFloat: true } constant => IrOperators.Float(constant.Type, constant.Value),
      IrConstRef { Type.IsFloat: true, Constant.Values: [var bits] } named => IrOperators.Float(named.Type, bits),
      _ => null
    };

    private static bool HasFraction(IrExpr value) => Constant(value) is { } number && number != Math.Floor(number);

    private static bool IsNegativeConstant(IrExpr value) => Constant(value) < 0;

    private bool IsPositive(IrExpr value) => this.IsNoZero(value) && this.IsNotNegative(value);

    /// <summary>The range of an integer, a constant of the module as its value.</summary>
    private ValueRange IntegerRange(IrExpr integer)
      => integer is IrConstRef { Constant.Values: [var value] } && integer.Type.Representation != IrType.U64 ? new(value, value) : this.RangeAt(integer, ValueRange.Of(integer.Type.Integral));

    /// <summary>Whether a float is never a zero.</summary>
    private bool IsNoZero(IrExpr value) => value switch {
      IrConst or IrConstRef => Constant(value) is { } number && number != 0,
      IrConvert { Operand: { Type.IsInteger: true } integer } => this.IntegerRange(integer) is { IsEmpty: false } range && (range.Min > 0 || range.Max < 0),
      _ => false
    };

    /// <summary>Whether a float is neither below zero nor -0.</summary>
    private bool IsNotNegative(IrExpr value) => value switch {
      IrConst or IrConstRef => Constant(value) is { } number && number >= 0 && !double.IsNegative(number),
      IrConvert { Operand: { Type.IsInteger: true } integer } => this.IntegerRange(integer).Min >= 0,
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Multiply } both => this.IsNotNegative(both.Left) && this.IsNotNegative(both.Right),
      _ => false
    };

    /// <summary>Whether a zero of a float is +0: that of an integer, of a sum, as perl computes it, or of a number not below zero.</summary>
    private bool HasPlusZero(IrExpr value)
      => value is IrConvert { Operand.Type.IsInteger: true } or IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } || (Constant(value) is { } number && number != 0) || this.IsNotNegative(value);

  }

}
