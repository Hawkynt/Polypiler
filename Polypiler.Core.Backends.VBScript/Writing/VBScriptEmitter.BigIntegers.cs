using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The integers no number of VBScript holds: those of any size (#3499, <see cref="IrBigInts"/>) and
  /// those of 64 bits (#3504). Both are a number up to 2^53 - 1 and an array of limbs beyond it
  /// (<see cref="VBScriptBigHelpers"/>). Neither needs <c>Set</c>, and VBScript copies an array it
  /// assigns, so a value is never changed through another name.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>The variable of the script that holds each constant past 2^53 - 1, in the order of their first use.</summary>
    private readonly Dictionary<BigInteger, string> _bigConstants = [];

    /// <summary>Whether a type holds integers past 2^53: one of 64 bits, an enum of 64 bits or an integer of any size.</summary>
    private static bool IsWide(IrType type) => type.IsBigInt || type.IsLong;

    private static string Truth(bool value) => value ? "True" : "False";

    /// <summary>A constant: the number, or the variable of the script that holds its limbs.</summary>
    private string EmitBigConstant(BigInteger value) {
      if (IsNumber(value))
        return BigLiteral(value);
      if (!this._bigConstants.TryGetValue(value, out var name))
        this._bigConstants[value] = name = VBScriptNaming.Free("ply_big" + (this._bigConstants.Count + 1).ToString(CultureInfo.InvariantCulture), this._moduleTaken);
      return name;
    }

    /// <summary>The declarations of the large constants and the statements that set them.</summary>
    private (string Dims, string Init) EmitBigConstants() => (
      string.Concat(this._bigConstants.Values.Select(name => $"Dim {name}\n")),
      string.Concat(this._bigConstants.Select(constant => $"  {constant.Value} = {BigLiteral(constant.Key)}\n")));

    private static bool IsNumber(BigInteger value) => BigInteger.Abs(value) <= VBScriptBigHelpers.LargestNumber;

    /// <summary>An integer written out: the number, or the sign and the limbs of 24 bits.</summary>
    private static string BigLiteral(BigInteger value) {
      if (IsNumber(value))
        return value.ToString(CultureInfo.InvariantCulture) + (BigInteger.Abs(value) > int.MaxValue ? ".0" : "");
      var limbs = new List<string>();
      for (var rest = BigInteger.Abs(value); !rest.IsZero; rest >>= 24)
        limbs.Add((rest & 0xFFFFFF).ToString(CultureInfo.InvariantCulture));
      return $"Array({value.Sign.ToString(CultureInfo.InvariantCulture)}, {string.Join(", ", limbs)})";
    }

    /// <summary>The elements of an array written out, a large constant as its limbs: a table is one statement, not a variable for each element.</summary>
    private string[] EmitElements(IrIntrinsic array, string[] written)
      => [.. array.Arguments.Select((element, index) => element switch {
        IrConst { Type.IsLong: true } constant => FormatIntLiteral(constant.Type.Integral, constant.Value),
        _ => written[index]
      })];

    private string FitLong(IrType type, string value) => $"{this.Use(VBScriptBigHelpers.Fit64)}({value}, {Truth(type.Integral.IsSigned)})";

    private string EmitBigUnary(IrUnaryOp op, IrType type, string operand) {
      var value = op == IrUnaryOp.BitNot ? $"{this.Use(VBScriptBigHelpers.Subtract)}(-1, {operand})" : $"{this.Use(VBScriptBigHelpers.Negate)}({operand})";
      return type.IsBigInt || op == IrUnaryOp.BitNot && type.Integral.IsSigned ? value
        : op == IrUnaryOp.NegateChecked ? this.FitLong(type, value)
        : this.WrapInteger(type.Integral, value);
    }

    /// <summary>
    /// An operator on two wide integers. On 64 bits its exact result is cut to the type, or tested where
    /// the operator traps; the bitwise ones, a quotient of unsigned numbers and a shift to the right stay
    /// inside the type. The one quotient of signed numbers outside it, -2^63 / -1, traps.
    /// </summary>
    private string EmitBigBinary(IrBinaryOp op, IrType type, IrExpr count, string left, string right) {
      if (TryComparisonOp(op, out var comparison))
        return $"({this.Use(VBScriptBigHelpers.Compare)}({left}, {right}) {comparison} 0)";

      var isLong = type.IsLong;
      var signed = type.Integral.IsSigned;
      if (isLong && op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical)
        right = count is IrConst { Value: var bits } ? (bits & 63).ToString(CultureInfo.InvariantCulture) : $"({right}) And 63";
      if (isLong && signed && op == IrBinaryOp.ShiftRightLogical)
        left = $"{this.Use(VBScriptHelpers.U64)}({left})";

      var value = this.Use(op switch {
        IrBinaryOp.Add or IrBinaryOp.AddChecked => VBScriptBigHelpers.Add,
        IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked => VBScriptBigHelpers.Subtract,
        IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked => VBScriptBigHelpers.Multiply,
        IrBinaryOp.Divide => VBScriptBigHelpers.Divide,
        IrBinaryOp.Remainder => isLong && signed ? VBScriptBigHelpers.Remainder64 : VBScriptBigHelpers.Remainder,
        IrBinaryOp.And => VBScriptBigHelpers.And,
        IrBinaryOp.Or => VBScriptBigHelpers.Or,
        IrBinaryOp.Xor => VBScriptBigHelpers.Xor,
        IrBinaryOp.ShiftLeft => VBScriptBigHelpers.ShiftLeft,
        _ => VBScriptBigHelpers.ShiftRight
      }) + $"({left}, {right})";
      if (!isLong)
        return value;

      return op switch {
        IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.ShiftLeft => this.WrapInteger(type.Integral, value),
        IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked => this.FitLong(type, value),
        IrBinaryOp.Divide when signed => this.FitLong(type, value),
        IrBinaryOp.ShiftRightLogical when signed => this.WrapInteger(type.Integral, value),
        _ => value
      };
    }

    /// <summary>A wide integer plus or minus one, of <c>++</c> and <c>--</c>.</summary>
    private string EmitBigStep(IrStep step, string current) {
      var value = $"{this.Use(step.Increment ? VBScriptBigHelpers.Add : VBScriptBigHelpers.Subtract)}({current}, 1)";
      return step.Trap ? this.FitLong(step.Type, value) : this.WrapInteger(step.Type.Integral, value);
    }

    /// <summary>
    /// A conversion from or to a wide integer. A narrower integer is a value of it as it is, but for one
    /// below zero made unsigned; a floating-point number is taken apart into limbs where it is large.
    /// </summary>
    private string EmitBigConvert(IrConvert convert, StringBuilder pre, int indent) {
      var (target, source) = (convert.Type, convert.Operand.Type);
      var value = this.EmitExpr(convert.Operand, pre, indent);
      var trap = convert.Contract == IrConversion.Trap;
      if (target.IsBigInt)
        return source.IsFloat ? $"{this.Use(VBScriptBigHelpers.Of)}({value})" : value;

      if (target.IsLong) {
        var integral = target.Integral;
        if (source.IsFloat)
          return $"{this.Use(VBScriptBigHelpers.FromFloat)}({value}, {Truth(integral.IsSigned)}, {Truth(trap)})";
        if (source.Integral == integral || !IsWide(source) && (integral.IsSigned || !source.Integral.IsSigned))
          return value;
        return trap ? this.FitLong(target, value) : this.WrapInteger(integral, value);
      }

      if (target.IsFloat)
        return $"{this.Use(VBScriptBigHelpers.ToDouble)}({value})";

      return this.WrapInteger(target.Integral, trap
        ? $"{this.Use(VBScriptHelpers.CheckRange)}({this.Use(VBScriptBigHelpers.Fit)}({value}), {MinDouble(target.Integral)}, {MaxDouble(target.Integral)})"
        : $"{this.Use(VBScriptBigHelpers.Low)}({value})");
    }

    /// <summary>The decimal digits of a wide integer, which <c>CStr</c> would write with an exponent from 10^15 on.</summary>
    private string EmitBigText(string value) => $"{this.Use(VBScriptBigHelpers.Text)}({value}, 10)";

    /// <summary>An operation of the numbers of 64 bits, or <see langword="null"/> for one no form of its own is needed for.</summary>
    private string? EmitLongIntrinsic(IrIntrinsic intrinsic, string[] args) {
      if (intrinsic.Arguments.Count == 0 || !intrinsic.Arguments[0].Type.IsLong)
        return null;

      var type = intrinsic.Arguments[0].Type;
      var signed = type.Integral.IsSigned;
      switch (intrinsic.Op) {
        case IrIntrinsicOp.Abs:
          return signed ? this.FitLong(type, $"{this.Use(VBScriptBigHelpers.Absolute)}({args[0]})") : args[0];
        case IrIntrinsicOp.Min:
          return $"{this.Use(VBScriptBigHelpers.Least)}({args[0]}, {args[1]})";
        case IrIntrinsicOp.Max:
          return $"{this.Use(VBScriptBigHelpers.Greatest)}({args[0]}, {args[1]})";
        case IrIntrinsicOp.Sign:
          return $"CLng({this.Use(VBScriptBigHelpers.Compare)}({args[0]}, 0))";
        case IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight: {
          var count = intrinsic.Arguments[1] is IrConst { Value: var bits }
            ? ((intrinsic.Op == IrIntrinsicOp.RotateLeft ? bits : -bits) & 63).ToString(CultureInfo.InvariantCulture)
            : intrinsic.Op == IrIntrinsicOp.RotateLeft ? $"({args[1]}) And 63" : $"(64 - (({args[1]}) And 63)) And 63";
          return $"{this.Use(VBScriptBigHelpers.Rotate64)}({args[0]}, {count}, {Truth(signed)})";
        }
        case IrIntrinsicOp.FormatDotNet or IrIntrinsicOp.FormatEcma:
          return this.EmitBigText(args[0]);
        case IrIntrinsicOp.FormatRadix when intrinsic.Arguments.Skip(1).All(argument => argument is IrConst): {
          var value = ((IrConst)intrinsic.Arguments[4]).Value == (long)RadixMode.TwoComplement ? $"{this.Use(VBScriptHelpers.U64)}({args[0]})" : args[0];
          return $"{this.Use(VBScriptBigHelpers.PaddedText)}({value}, {args[1]}, {args[2]}, {args[3]})";
        }
        default:
          return null;
      }
    }

  }

}
